using System.Globalization;
using Microsoft.Data.Sqlite;

namespace ClipVault.Library;

public sealed partial class LibraryStore
{
    internal const int MaxCategoryAliases = 50;

    private const string CreateRelationTablesSql = """
        CREATE TABLE IF NOT EXISTS content_groups (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            created_at TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS content_group_members (
            group_id INTEGER NOT NULL REFERENCES content_groups(id) ON DELETE CASCADE,
            entry_id INTEGER NOT NULL UNIQUE REFERENCES entries(id) ON DELETE CASCADE,
            position INTEGER NOT NULL DEFAULT 0,
            PRIMARY KEY(group_id, entry_id));
        CREATE TABLE IF NOT EXISTS entry_segment_matches (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
            related_entry_id INTEGER NOT NULL REFERENCES entries(id) ON DELETE CASCADE,
            from_start REAL, from_end REAL, to_start REAL, to_end REAL,
            match_kind TEXT NOT NULL DEFAULT 'overlap' CHECK(match_kind IN ('contains','contained_by','overlap')),
            confidence REAL NOT NULL DEFAULT 1,
            note TEXT NOT NULL DEFAULT '',
            created_at TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT '',
            CHECK(entry_id <> related_entry_id),
            CHECK((from_start IS NULL AND from_end IS NULL) OR from_end > from_start),
            CHECK((to_start IS NULL AND to_end IS NULL) OR to_end > to_start));
        CREATE TABLE IF NOT EXISTS person_name_usages (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            person_id INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
            name TEXT NOT NULL,
            kind TEXT NOT NULL DEFAULT 'stage' CHECK(kind IN ('stage','alias')),
            valid_from TEXT NOT NULL DEFAULT '',
            valid_to TEXT NOT NULL DEFAULT '',
            position INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT '',
            UNIQUE(person_id, name, kind, valid_from));
        CREATE TABLE IF NOT EXISTS social_platforms (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            key TEXT NOT NULL UNIQUE,
            name TEXT NOT NULL,
            url_template TEXT NOT NULL DEFAULT '',
            is_builtin INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT '');
        CREATE TABLE IF NOT EXISTS person_social_accounts (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            person_id INTEGER NOT NULL REFERENCES people(id) ON DELETE CASCADE,
            platform_id INTEGER NOT NULL REFERENCES social_platforms(id) ON DELETE CASCADE,
            handle TEXT NOT NULL,
            display_name TEXT NOT NULL DEFAULT '',
            url TEXT NOT NULL DEFAULT '',
            is_primary INTEGER NOT NULL DEFAULT 0,
            valid_from TEXT NOT NULL DEFAULT '',
            valid_to TEXT NOT NULL DEFAULT '',
            position INTEGER NOT NULL DEFAULT 0,
            created_at TEXT NOT NULL DEFAULT '',
            updated_at TEXT NOT NULL DEFAULT '',
            UNIQUE(person_id, platform_id, handle, valid_from));
        CREATE TABLE IF NOT EXISTS category_aliases (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            category_id INTEGER NOT NULL REFERENCES categories(id) ON DELETE CASCADE,
            name TEXT NOT NULL COLLATE NOCASE UNIQUE,
            created_at TEXT NOT NULL DEFAULT '');
        """;

    private const string RelationIndexesSql = """
        CREATE UNIQUE INDEX IF NOT EXISTS ux_categories_slug ON categories(slug) WHERE slug <> '';
        CREATE INDEX IF NOT EXISTS idx_category_aliases_category ON category_aliases(category_id);
        CREATE INDEX IF NOT EXISTS idx_person_name_usages_person ON person_name_usages(person_id, position);
        CREATE INDEX IF NOT EXISTS idx_person_social_accounts_person ON person_social_accounts(person_id, position);
        CREATE INDEX IF NOT EXISTS idx_content_group_members_entry ON content_group_members(entry_id);
        CREATE INDEX IF NOT EXISTS idx_entry_segment_matches_entry ON entry_segment_matches(entry_id);
        CREATE INDEX IF NOT EXISTS idx_entry_segment_matches_related ON entry_segment_matches(related_entry_id);
        CREATE INDEX IF NOT EXISTS idx_entry_people_name_usage ON entry_people(name_usage_id);
        """;

    private static readonly (string Key, string Name, string Template)[] BuiltinSocialPlatforms =
    [
        ("bilibili", "哔哩哔哩", "https://space.bilibili.com/{handle}"),
        ("douyin", "抖音", "https://www.douyin.com/user/{handle}"),
        ("weibo", "微博", "https://weibo.com/{handle}"),
        ("youtube", "YouTube", "https://www.youtube.com/@{handle}"),
        ("x", "X", "https://x.com/{handle}"),
        ("instagram", "Instagram", "https://www.instagram.com/{handle}"),
    ];

    internal static void SeedSocialPlatforms(SqliteConnection conn, SqliteTransaction? tx)
    {
        string now = NowIso();
        foreach (var (key, name, template) in BuiltinSocialPlatforms)
        {
            ExecTx(conn, tx,
                "INSERT OR IGNORE INTO social_platforms(key, name, url_template, is_builtin, created_at, updated_at) " +
                "VALUES($key, $name, $template, 1, $now, $now)",
                ("$key", key), ("$name", name), ("$template", template), ("$now", now));
        }
    }

    /// <summary>schema v3 → v4：旧曾用名作为已结束的艺名使用导入，类别补 slug 和时间戳。</summary>
    private static void MigrateRelationSchema(SqliteConnection conn, SqliteTransaction tx, long userVersion)
    {
        if (userVersion >= 4) return;
        string now = NowIso();
        ExecTx(conn, tx,
            "INSERT OR IGNORE INTO person_name_usages(person_id, name, kind, valid_from, valid_to, position, created_at, updated_at) " +
            "SELECT person_id, name, 'stage', '', 'legacy', position, $now, $now FROM person_former_names",
            ("$now", now));
        var categories = new List<(long Id, string Name)>();
        using (var cmd = Cmd(conn, tx, "SELECT id, name FROM categories WHERE slug='' OR created_at=''"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read()) categories.Add((r.GetInt64(0), r.GetString(1)));
        }
        foreach (var (id, name) in categories)
        {
            string slug = UniqueCategorySlug(conn, tx, name, id);
            ExecTx(conn, tx,
                "UPDATE categories SET slug=$slug, created_at=CASE WHEN created_at='' THEN $now ELSE created_at END, " +
                "updated_at=CASE WHEN updated_at='' THEN $now ELSE updated_at END WHERE id=$id",
                ("$slug", slug), ("$now", now), ("$id", id));
        }
    }

    // ---------------------------------------------------------------- 类别别名

    private static long ResolveCategoryId(SqliteConnection conn, SqliteTransaction tx, string name)
    {
        name = (name ?? "").Trim();
        if (name.Length == 0) throw new InvalidOperationException("类别名称不能为空");
        if (ScalarLong(conn, tx, "SELECT id FROM categories WHERE name=$name COLLATE NOCASE LIMIT 1", ("$name", name)) is long byName)
            return byName;
        if (ScalarLong(conn, tx, "SELECT category_id FROM category_aliases WHERE name=$name COLLATE NOCASE LIMIT 1", ("$name", name)) is long byAlias)
            return byAlias;
        string slug = UniqueCategorySlug(conn, tx, name, null);
        string now = NowIso();
        ExecTx(conn, tx,
            "INSERT INTO categories(name, slug, created_at, updated_at) VALUES($name, $slug, $now, $now)",
            ("$name", name), ("$slug", slug), ("$now", now));
        return (long)Scalar(conn, tx, "SELECT last_insert_rowid()")!;
    }

    private static string UniqueCategorySlug(SqliteConnection conn, SqliteTransaction tx, string name, long? exceptId)
    {
        string baseSlug = EntitySlug(name);
        if (baseSlug.Length == 0) baseSlug = "category-" + Convert.ToInt64(Scalar(conn, tx, "SELECT COALESCE(MAX(id), 0) + 1 FROM categories"), CultureInfo.InvariantCulture);
        string slug = baseSlug;
        int suffix = 2;
        while (ScalarLong(conn, tx,
            exceptId is long id
                ? "SELECT id FROM categories WHERE slug=$slug AND id<>$id LIMIT 1"
                : "SELECT id FROM categories WHERE slug=$slug LIMIT 1",
            ("$slug", slug), ("$id", exceptId ?? 0)) is long)
        {
            slug = $"{baseSlug}-{suffix++}";
        }
        return slug;
    }

    /// <summary>类别目录的搜索名（规范名称 + 别名），用于输入自动补全。</summary>
    public List<string> GetAllCategoryNamesWithAliases()
    {
        using var conn = Open();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in QueryStrings(conn, null, "SELECT name FROM categories UNION SELECT name FROM category_aliases"))
            names.Add(name);
        return names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public List<string> GetCategoryAliases(long categoryId)
    {
        using var conn = Open();
        return QueryStrings(conn, null, "SELECT name FROM category_aliases WHERE category_id=$id ORDER BY name", ("$id", categoryId));
    }

    public void SetCategoryAliases(long categoryId, IReadOnlyList<string> aliases)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM categories WHERE id=$id", ("$id", categoryId)) == 0)
            throw new InvalidOperationException("类别不存在或已被删除");
        SetCategoryAliasesCore(conn, tx, categoryId, "", aliases);
        tx.Commit();
    }

    internal static void SetCategoryAliasesCore(SqliteConnection conn, SqliteTransaction tx, long categoryId, string canonicalName, IReadOnlyList<string> aliases)
    {
        var names = NormalizeNames(aliases).Where(n => n.Length <= 80).ToList();
        if (names.Count > MaxCategoryAliases)
            throw new InvalidOperationException($"每个类别最多 {MaxCategoryAliases} 个别名");
        string canonical = canonicalName.Length > 0
            ? canonicalName
            : (Scalar(conn, tx, "SELECT name FROM categories WHERE id=$id", ("$id", categoryId)) as string) ?? "";
        ExecTx(conn, tx, "DELETE FROM category_aliases WHERE category_id=$id", ("$id", categoryId));
        foreach (string name in names.Where(n => !string.Equals(n, canonical, StringComparison.OrdinalIgnoreCase)))
        {
            ExecTx(conn, tx,
                "INSERT INTO category_aliases(category_id, name, created_at) VALUES($id, $name, $now)",
                ("$id", categoryId), ("$name", name), ("$now", NowIso()));
        }
    }

    // ---------------------------------------------------------------- 条目关系

    /// <summary>
    /// 解析关系引用：编号优先（排除自身），编号为空时按 #&lt;id&gt; 引用精确命中。
    /// 引用无法解析时返回 null，由调用方给出面向用户的错误。
    /// </summary>
    private static (long Id, string Code, string Title)? ResolveEntryRef(SqliteConnection conn, SqliteTransaction tx, string reference, long entryId)
    {
        string trimmed = (reference ?? "").Trim();
        if (trimmed.Length == 0) return null;
        if (EntryRelationRef.ParseIdRef(trimmed) is long refId)
        {
            using var byId = Cmd(conn, tx, "SELECT id, code, title FROM entries WHERE id=$id AND id<>$self LIMIT 1", ("$id", refId), ("$self", entryId));
            using var idReader = byId.ExecuteReader();
            return idReader.Read() ? (idReader.GetInt64(0), idReader.GetString(1), idReader.GetString(2)) : null;
        }
        using var cmd = Cmd(conn, tx, "SELECT id, code, title FROM entries WHERE code=$code AND id<>$id LIMIT 1", ("$code", trimmed), ("$id", entryId));
        using var r = cmd.ExecuteReader();
        return r.Read() ? (r.GetInt64(0), r.GetString(1), r.GetString(2)) : null;
    }

    private static void ApplyRelationMetadata(SqliteConnection conn, SqliteTransaction tx, long entryId, EntryMetadata meta)
    {
        ReplaceContentGroup(conn, tx, entryId, EntryRelationRef.NormalizeRefs(meta.ContentGroupCodes));
        var matches = EntrySegmentMatch.ParseText(meta.SegmentMatchText, reference => ResolveEntryRef(conn, tx, reference, entryId));
        if (matches.Count > MaxEntryRelations)
            throw new InvalidOperationException($"每个条目最多 {MaxEntryRelations} 条片段映射");
        ExecTx(conn, tx, "DELETE FROM entry_segment_matches WHERE entry_id=$id", ("$id", entryId));
        foreach (var m in matches)
        {
            ExecTx(conn, tx, """
                INSERT INTO entry_segment_matches(entry_id, related_entry_id, from_start, from_end, to_start, to_end, match_kind, confidence, note, created_at, updated_at)
                VALUES($id, $related, $fs, $fe, $ts, $te, $kind, $confidence, $note, $now, $now)
                """,
                ("$id", entryId), ("$related", m.RelatedEntryId),
                ("$fs", (object?)m.FromStart ?? DBNull.Value), ("$fe", (object?)m.FromEnd ?? DBNull.Value),
                ("$ts", (object?)m.ToStart ?? DBNull.Value), ("$te", (object?)m.ToEnd ?? DBNull.Value),
                ("$kind", m.MatchKind), ("$confidence", m.Confidence), ("$note", m.Note), ("$now", NowIso()));
        }
    }

    private static void ReplaceContentGroup(SqliteConnection conn, SqliteTransaction tx, long entryId, List<string> refs)
    {
        if (refs.Count + 1 > MaxContentGroupMembers)
            throw new InvalidOperationException($"同内容组最多 {MaxContentGroupMembers} 个成员");
        var memberIds = new List<long>();
        foreach (string reference in refs)
        {
            var target = ResolveEntryRef(conn, tx, reference, entryId)
                ?? throw new InvalidOperationException($"同内容组找不到条目：{reference}");
            memberIds.Add(target.Id);
        }
        long? groupId = null;
        if (memberIds.Count > 0)
        {
            foreach (long id in memberIds)
            {
                groupId ??= ScalarLong(conn, tx, "SELECT group_id FROM content_group_members WHERE entry_id=$id LIMIT 1", ("$id", id));
                if (groupId != null) break;
            }
        }
        ExecTx(conn, tx, "DELETE FROM content_group_members WHERE entry_id=$id", ("$id", entryId));
        if (memberIds.Count == 0)
        {
            ExecTx(conn, tx, "DELETE FROM content_groups WHERE id NOT IN (SELECT group_id FROM content_group_members)");
            return;
        }
        if (groupId is null)
        {
            string now = NowIso();
            ExecTx(conn, tx, "INSERT INTO content_groups(created_at, updated_at) VALUES($now, $now)", ("$now", now));
            groupId = (long)Scalar(conn, tx, "SELECT last_insert_rowid()")!;
        }
        int count = Convert.ToInt32(Scalar(conn, tx,
            "SELECT COUNT(*) FROM content_group_members WHERE group_id=$id", ("$id", groupId.Value)), CultureInfo.InvariantCulture);
        if (count + memberIds.Count + 1 > MaxContentGroupMembers)
            throw new InvalidOperationException($"同内容组最多 {MaxContentGroupMembers} 个成员");
        ExecTx(conn, tx, "INSERT OR REPLACE INTO content_group_members(group_id, entry_id, position) VALUES($g, $id, 0)",
            ("$g", groupId.Value), ("$id", entryId));
        for (int i = 0; i < memberIds.Count; i++)
        {
            ExecTx(conn, tx, "INSERT OR REPLACE INTO content_group_members(group_id, entry_id, position) VALUES($g, $id, $pos)",
                ("$g", groupId.Value), ("$id", memberIds[i]), ("$pos", i + 1));
        }
        ExecTx(conn, tx, "UPDATE content_groups SET updated_at=$now WHERE id=$id", ("$now", NowIso()), ("$id", groupId.Value));
    }

    // ---------------------------------------------------------------- 人员名字与社交账号

    public List<PersonNameUsage> GetPersonNameUsages(long personId)
    {
        using var conn = Open();
        return LoadNameUsages(conn, null, personId);
    }

    private static List<PersonNameUsage> LoadNameUsages(SqliteConnection conn, SqliteTransaction? tx, long personId)
    {
        var list = new List<PersonNameUsage>();
        using var cmd = Cmd(conn, tx,
            "SELECT id, person_id, name, kind, valid_from, valid_to, position FROM person_name_usages WHERE person_id=$id ORDER BY position, id",
            ("$id", personId));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new PersonNameUsage
            {
                Id = r.GetInt64(0),
                PersonId = r.GetInt64(1),
                Name = r.GetString(2),
                Kind = r.GetString(3),
                ValidFrom = r.GetString(4),
                ValidTo = r.GetString(5),
                Position = r.GetInt32(6),
            });
        }
        return list;
    }

    public List<PersonSocialAccount> GetPersonSocialAccounts(long personId)
    {
        using var conn = Open();
        return LoadSocialAccounts(conn, null, personId);
    }

    private static List<PersonSocialAccount> LoadSocialAccounts(SqliteConnection conn, SqliteTransaction? tx, long personId)
    {
        var list = new List<PersonSocialAccount>();
        using var cmd = Cmd(conn, tx, """
            SELECT sa.id, sa.person_id, sa.platform_id, sp.key, sp.name, sa.handle, sa.display_name, sa.url,
                   sa.is_primary, sa.valid_from, sa.valid_to, sa.position
            FROM person_social_accounts sa JOIN social_platforms sp ON sp.id = sa.platform_id
            WHERE sa.person_id=$id ORDER BY sa.position, sa.id
            """, ("$id", personId));
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new PersonSocialAccount
            {
                Id = r.GetInt64(0),
                PersonId = r.GetInt64(1),
                PlatformId = r.GetInt64(2),
                PlatformKey = r.GetString(3),
                PlatformName = r.GetString(4),
                Handle = r.GetString(5),
                DisplayName = r.GetString(6),
                Url = r.GetString(7),
                IsPrimary = r.GetInt32(8) != 0,
                ValidFrom = r.GetString(9),
                ValidTo = r.GetString(10),
                Position = r.GetInt32(11),
            });
        }
        return list;
    }

    public List<SocialPlatformRecord> GetAllSocialPlatforms()
    {
        using var conn = Open();
        var list = new List<SocialPlatformRecord>();
        using var cmd = Cmd(conn, null, "SELECT id, key, name, url_template, is_builtin FROM social_platforms ORDER BY is_builtin DESC, name COLLATE NOCASE");
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            list.Add(new SocialPlatformRecord
            {
                Id = r.GetInt64(0),
                Key = r.GetString(1),
                Name = r.GetString(2),
                UrlTemplate = r.GetString(3),
                IsBuiltin = r.GetInt32(4) != 0,
            });
        }
        return list;
    }

    public long AddSocialPlatform(string name, string urlTemplate = "")
    {
        string trimmed = (name ?? "").Trim();
        if (trimmed.Length == 0) throw new InvalidOperationException("社交平台名称不能为空");
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        string key = EnsureSocialPlatformKey(conn, tx, trimmed);
        ExecTx(conn, tx,
            "INSERT OR IGNORE INTO social_platforms(key, name, url_template, is_builtin, created_at, updated_at) VALUES($key, $name, $template, 0, $now, $now)",
            ("$key", key), ("$name", trimmed), ("$template", (urlTemplate ?? "").Trim()), ("$now", NowIso()));
        long id = ScalarLong(conn, tx, "SELECT id FROM social_platforms WHERE key=$key", ("$key", key))
            ?? throw new InvalidOperationException("社交平台创建失败");
        tx.Commit();
        return id;
    }

    private static string EnsureSocialPlatformKey(SqliteConnection conn, SqliteTransaction? tx, string name)
    {
        string key = EntitySlug(name);
        if (key.Length == 0) key = "platform-" + Guid.NewGuid().ToString("N")[..8];
        int suffix = 2;
        string candidate = key;
        while (ScalarLong(conn, tx, "SELECT id FROM social_platforms WHERE key=$key LIMIT 1", ("$key", candidate)) is long)
            candidate = $"{key}-{suffix++}";
        return candidate;
    }

    private static long ResolveSocialPlatformId(SqliteConnection conn, SqliteTransaction tx, string keyOrName)
    {
        string value = (keyOrName ?? "").Trim();
        if (value.Length == 0) throw new InvalidOperationException("社交平台不能为空");
        if (ScalarLong(conn, tx, "SELECT id FROM social_platforms WHERE key=$value COLLATE NOCASE OR name=$value COLLATE NOCASE LIMIT 1", ("$value", value)) is long id)
            return id;
        string key = EnsureSocialPlatformKey(conn, tx, value);
        string now = NowIso();
        ExecTx(conn, tx,
            "INSERT INTO social_platforms(key, name, url_template, is_builtin, created_at, updated_at) VALUES($key, $name, '', 0, $now, $now)",
            ("$key", key), ("$name", value), ("$now", now));
        return (long)Scalar(conn, tx, "SELECT last_insert_rowid()")!;
    }

    internal static void ReplacePersonNameUsages(SqliteConnection conn, SqliteTransaction tx, long personId, IReadOnlyList<PersonNameUsage> usages)
    {
        if (usages.Count > MaxPersonNames)
            throw new InvalidOperationException($"每个人员最多 {MaxPersonNames} 条艺名使用记录");
        ExecTx(conn, tx, "DELETE FROM person_name_usages WHERE person_id=$id", ("$id", personId));
        foreach (var usage in usages)
        {
            string name = (usage.Name ?? "").Trim();
            if (name.Length == 0) continue;
            string from = PersonNameUsage.ValidateDate(usage.ValidFrom ?? "", 1);
            string to = PersonNameUsage.ValidateDate(usage.ValidTo ?? "", 1);
            string now = NowIso();
            ExecTx(conn, tx, """
                INSERT OR REPLACE INTO person_name_usages(person_id, name, kind, valid_from, valid_to, position, created_at, updated_at)
                VALUES($id, $name, 'stage', $from, $to, $pos, $now, $now)
                """, ("$id", personId), ("$name", name), ("$from", from), ("$to", to), ("$pos", usage.Position), ("$now", now));
        }
    }

    internal static void ReplacePersonSocialAccounts(SqliteConnection conn, SqliteTransaction tx, long personId, IReadOnlyList<PersonSocialAccount> accounts)
    {
        if (accounts.Count > MaxPersonSocialAccounts)
            throw new InvalidOperationException($"每个人员最多 {MaxPersonSocialAccounts} 个社交账号");
        ExecTx(conn, tx, "DELETE FROM person_social_accounts WHERE person_id=$id", ("$id", personId));
        foreach (var account in accounts)
        {
            long platformId = ResolveSocialPlatformId(conn, tx, account.PlatformKey);
            string from = PersonNameUsage.ValidateDate(account.ValidFrom ?? "", 1);
            string to = PersonNameUsage.ValidateDate(account.ValidTo ?? "", 1);
            string now = NowIso();
            ExecTx(conn, tx, """
                INSERT OR REPLACE INTO person_social_accounts(person_id, platform_id, handle, display_name, url, is_primary, valid_from, valid_to, position, created_at, updated_at)
                VALUES($id, $platform, $handle, $display, $url, $primary, $from, $to, $pos, $now, $now)
                """, ("$id", personId), ("$platform", platformId), ("$handle", account.Handle.Trim()),
                ("$display", (account.DisplayName ?? "").Trim()), ("$url", (account.Url ?? "").Trim()),
                ("$primary", account.IsPrimary ? 1 : 0), ("$from", from), ("$to", to), ("$pos", account.Position), ("$now", now));
        }
    }

    internal static string ResolveDisplayName(SqliteConnection conn, SqliteTransaction tx, long personId, string requestedName, string realName)
    {
        string fallback = (requestedName ?? "").Trim();
        if (fallback.Length == 0) fallback = (realName ?? "").Trim();
        if ((realName ?? "").Trim().Length > 0) return fallback;
        using var cmd = Cmd(conn, tx, """
            SELECT name FROM person_name_usages
            WHERE person_id=$id AND kind='stage' AND valid_to=''
            ORDER BY valid_from DESC, id DESC LIMIT 1
            """, ("$id", personId));
        return cmd.ExecuteScalar() as string is { Length: > 0 } latest ? latest : fallback;
    }

    // ---------------------------------------------------------------- 备份导入

    private static void ImportSocialPlatforms(SqliteConnection conn, SqliteTransaction tx, IReadOnlyList<SocialPlatformRecord>? platforms)
    {
        foreach (var p in platforms ?? [])
        {
            string key = (p.Key ?? "").Trim();
            if (key.Length == 0) continue;
            ExecTx(conn, tx,
                "INSERT OR IGNORE INTO social_platforms(key, name, url_template, is_builtin, created_at, updated_at) VALUES($key, $name, $template, $builtin, $now, $now)",
                ("$key", key), ("$name", (p.Name ?? "").Trim()), ("$template", p.UrlTemplate ?? ""),
                ("$builtin", p.IsBuiltin ? 1 : 0), ("$now", NowIso()));
        }
    }

    private static void ImportContentGroups(SqliteConnection conn, SqliteTransaction tx,
        IReadOnlyList<ContentGroupImportRecord>? groups, Dictionary<string, long> keyToId)
    {
        foreach (var group in groups ?? [])
        {
            var memberIds = group.EntryKeys
                .Where(k => keyToId.ContainsKey(k))
                .Select(k => keyToId[k])
                .Distinct()
                .Take(MaxContentGroupMembers)
                .ToList();
            if (memberIds.Count < 2) continue;
            string now = NowIso();
            ExecTx(conn, tx, "INSERT INTO content_groups(created_at, updated_at) VALUES($now, $now)", ("$now", now));
            long groupId = (long)Scalar(conn, tx, "SELECT last_insert_rowid()")!;
            for (int i = 0; i < memberIds.Count; i++)
            {
                ExecTx(conn, tx,
                    "INSERT OR REPLACE INTO content_group_members(group_id, entry_id, position) VALUES($g, $id, $pos)",
                    ("$g", groupId), ("$id", memberIds[i]), ("$pos", i));
            }
        }
    }

    private static void ImportSegmentMatches(SqliteConnection conn, SqliteTransaction tx,
        IReadOnlyList<SegmentMatchImportRecord>? matches, Dictionary<string, long> keyToId)
    {
        foreach (var m in matches ?? [])
        {
            if (!keyToId.TryGetValue(m.FromEntryKey, out long fromId) || !keyToId.TryGetValue(m.ToEntryKey, out long toId) || fromId == toId)
                continue;
            int count = Convert.ToInt32(Scalar(conn, tx,
                "SELECT COUNT(*) FROM entry_segment_matches WHERE entry_id=$id", ("$id", fromId)), CultureInfo.InvariantCulture);
            if (count >= MaxEntryRelations) continue;
            string kind = m.MatchKind is string k && k is MatchKindContains or MatchKindContainedBy or MatchKindOverlap ? k : MatchKindOverlap;
            string now = NowIso();
            ExecTx(conn, tx, """
                INSERT INTO entry_segment_matches(entry_id, related_entry_id, from_start, from_end, to_start, to_end, match_kind, confidence, note, created_at, updated_at)
                VALUES($from, $to, $fs, $fe, $ts, $te, $kind, $confidence, $note, $now, $now)
                """, ("$from", fromId), ("$to", toId),
                ("$fs", (object?)m.FromStart ?? DBNull.Value), ("$fe", (object?)m.FromEnd ?? DBNull.Value),
                ("$ts", (object?)m.ToStart ?? DBNull.Value), ("$te", (object?)m.ToEnd ?? DBNull.Value),
                ("$kind", kind), ("$confidence", m.Confidence), ("$note", m.Note ?? ""), ("$now", now));
        }
    }
}
