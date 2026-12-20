using System.Globalization;
using Microsoft.Data.Sqlite;

namespace ClipVault.Library;

public sealed partial class LibraryStore
{
    // ---------------------------------------------------------------- 人员

    public PersonRecord? GetPerson(long id)
    {
        using var conn = Open();
        return LoadPerson(conn, null, id);
    }

    public List<PersonRecord> GetAllPeople()
    {
        using var conn = Open();
        var list = new List<PersonRecord>();
        var map = new Dictionary<long, PersonRecord>();
        using (var cmd = Cmd(conn, null,
            "SELECT id, name, real_name, birthday, birthplace, bio, created_at, updated_at FROM people ORDER BY name COLLATE NOCASE, id"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                var p = new PersonRecord
                {
                    Id = r.GetInt64(0),
                    Name = r.GetString(1),
                    RealName = r.GetString(2),
                    Birthday = r.GetString(3),
                    Birthplace = r.GetString(4),
                    Bio = r.GetString(5),
                    CreatedAt = r.GetString(6),
                    UpdatedAt = r.GetString(7),
                };
                list.Add(p);
                map[p.Id] = p;
            }
        }
        using (var cmd = Cmd(conn, null, "SELECT person_id, name FROM person_former_names ORDER BY person_id, position, name"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (map.TryGetValue(r.GetInt64(0), out var p)) p.FormerNames.Add(r.GetString(1));
            }
        }
        foreach (var pair in map)
        {
            pair.Value.NameUsages = LoadNameUsages(conn, null, pair.Key);
            pair.Value.SocialAccounts = LoadSocialAccounts(conn, null, pair.Key);
        }
        using (var cmd = Cmd(conn, null, "SELECT person_id, asset, kind FROM person_images ORDER BY person_id, kind DESC, position, asset"))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (!map.TryGetValue(r.GetInt64(0), out var p)) continue;
                string asset = r.GetString(1);
                if (r.GetString(2) == "avatar")
                    p.AvatarAsset = asset;
                else
                    p.Photos.Add(asset);
            }
        }
        return list;
    }

    public PersonDetail? GetPersonDetail(long id, int worksLimit = 500)
    {
        var person = GetPerson(id);
        if (person == null) return null;
        var asActor = Search(new EntryQuery { PersonId = id, PersonRole = RoleActor }, worksLimit, 0);
        var asDirector = Search(new EntryQuery { PersonId = id, PersonRole = RoleDirector }, worksLimit, 0);
        return new PersonDetail
        {
            Person = person,
            ActorEntries = asActor.Entries,
            DirectorEntries = asDirector.Entries,
            ActorCount = asActor.TotalCount,
            DirectorCount = asDirector.TotalCount,
        };
    }

    public void UpdatePerson(long id, PersonUpdateInput input)
    {
        string requestedName = (input.Name ?? "").Trim();
        string realName = (input.RealName ?? "").Trim();
        var usages = PersonNameUsage.ParseText(input.NameUsageText);
        var accounts = PersonSocialAccount.ParseText(input.SocialAccountText);
        if (requestedName.Length == 0 && realName.Length == 0 && usages.All(u => u.ValidTo.Length > 0))
            throw new InvalidOperationException("人员姓名不能为空");
        string birthday = (input.Birthday ?? "").Trim();
        if (birthday.Length > 0
            && !DateOnly.TryParseExact(birthday, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new InvalidOperationException("生日格式需为 yyyy-MM-dd");
        string birthplace = (input.Birthplace ?? "").Trim();
        string bio = (input.Bio ?? "").Trim();
        var formerNames = NormalizeNames(input.FormerNames).Where(n => !string.Equals(n, requestedName, StringComparison.OrdinalIgnoreCase)).ToList();
        var now = NowIso();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM people WHERE id=$id", ("$id", id)) == 0)
            throw new InvalidOperationException("人员不存在或已被删除");
        try
        {
            ReplacePersonNameUsages(conn, tx, id, usages);
            ReplacePersonSocialAccounts(conn, tx, id, accounts);
            string displayName = realName.Length > 0 && requestedName.Length > 0
                ? requestedName
                : ResolveDisplayName(conn, tx, id, requestedName, realName);
            if (displayName.Length == 0) throw new InvalidOperationException("人员姓名不能为空");
            if (ScalarLong(conn, tx, "SELECT id FROM people WHERE name=$name AND id<>$id LIMIT 1", ("$name", displayName), ("$id", id)) is long other)
                throw new InvalidOperationException($"人员姓名已存在（id={other}）：{displayName}");
            ExecTx(conn, tx,
                "UPDATE people SET name=$name, real_name=$realName, birthday=$birthday, birthplace=$birthplace, bio=$bio, updated_at=$now WHERE id=$id",
                ("$name", displayName), ("$realName", realName), ("$birthday", birthday), ("$birthplace", birthplace),
                ("$bio", bio), ("$now", now), ("$id", id));
            ExecTx(conn, tx, "DELETE FROM person_former_names WHERE person_id=$id", ("$id", id));
            for (int i = 0; i < formerNames.Count; i++)
            {
                ExecTx(conn, tx,
                    "INSERT OR IGNORE INTO person_former_names(person_id, name, position) VALUES($id, $name, $pos)",
                    ("$id", id), ("$name", formerNames[i]), ("$pos", i));
            }
            foreach (long entryId in QueryIds(conn, tx, "SELECT DISTINCT entry_id FROM entry_people WHERE person_id=$id", ("$id", id)))
                SyncFts(conn, tx, entryId);
            AddActivity(conn, tx, ActivityEdit, null, $"编辑人员：{displayName}");
            tx.Commit();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            try
            {
                tx.Rollback();
            }
            catch
            {
                /* ignore */
            }
            throw new InvalidOperationException($"人员姓名或别名冲突：{requestedName}", ex);
        }
    }

    private static PersonRecord? LoadPerson(SqliteConnection conn, SqliteTransaction? tx, long id)
    {
        PersonRecord? person = null;
        using (var cmd = Cmd(conn, tx,
            "SELECT id, name, real_name, birthday, birthplace, bio, created_at, updated_at FROM people WHERE id=$id LIMIT 1", ("$id", id)))
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                person = new PersonRecord
                {
                    Id = r.GetInt64(0),
                    Name = r.GetString(1),
                    RealName = r.GetString(2),
                    Birthday = r.GetString(3),
                    Birthplace = r.GetString(4),
                    Bio = r.GetString(5),
                    CreatedAt = r.GetString(6),
                    UpdatedAt = r.GetString(7),
                };
            }
        }
        if (person == null) return null;
        using (var cmd = Cmd(conn, tx, "SELECT name FROM person_former_names WHERE person_id=$id ORDER BY position, name", ("$id", id)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
                person.FormerNames.Add(r.GetString(0));
        }
        person.NameUsages = LoadNameUsages(conn, tx, id);
        person.SocialAccounts = LoadSocialAccounts(conn, tx, id);
        using (var cmd = Cmd(conn, tx,
            "SELECT asset, kind FROM person_images WHERE person_id=$id ORDER BY CASE kind WHEN 'avatar' THEN 0 ELSE 1 END, position, asset", ("$id", id)))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                if (r.GetString(1) == "avatar")
                    person.AvatarAsset = r.GetString(0);
                else
                    person.Photos.Add(r.GetString(0));
            }
        }
        return person;
    }

    // ---------------------------------------------------------------- 类别 / 系列 / 出版商

    private static string EntityTable(string kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        EntityCategory => "categories",
        EntitySeries => "series",
        EntityPublisher => "publishers",
        _ => throw new InvalidOperationException("未知实体类型：" + kind),
    };

    private static string EntityLabel(string kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        EntityCategory => "类别",
        EntitySeries => "系列",
        EntityPublisher => "出版商",
        _ => "实体",
    };

    public long? FindNamedEntityId(string kind, string name)
    {
        string table = EntityTable(kind);
        name = (name ?? "").Trim();
        if (name.Length == 0) return null;
        using var conn = Open();
        if (string.Equals(kind, EntityCategory, StringComparison.OrdinalIgnoreCase)
            && ScalarLong(conn, null, "SELECT category_id FROM category_aliases WHERE name=$name COLLATE NOCASE LIMIT 1", ("$name", name)) is long aliasId)
            return aliasId;
        return ScalarLong(conn, null, $"SELECT id FROM {table} WHERE name=$name COLLATE NOCASE LIMIT 1", ("$name", name));
    }

    public NamedEntityRecord? GetNamedEntity(string kind, long id)
    {
        string table = EntityTable(kind);
        using var conn = Open();
        string select = string.Equals(table, "categories", StringComparison.Ordinal)
            ? "SELECT id, name, description, slug, merged_into_id FROM categories WHERE id=$id LIMIT 1"
            : $"SELECT id, name, description, '', NULL FROM {table} WHERE id=$id LIMIT 1";
        NamedEntityRecord? record = null;
        using (var cmd = Cmd(conn, null, select, ("$id", id)))
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                record = new NamedEntityRecord
                {
                    Id = r.GetInt64(0),
                    Name = r.GetString(1),
                    Description = r.GetString(2),
                    Slug = r.GetString(3),
                    MergedIntoId = r.IsDBNull(4) ? null : r.GetInt64(4),
                };
            }
        }
        if (record != null && string.Equals(table, "categories", StringComparison.Ordinal))
            record.Aliases = QueryStrings(conn, null, "SELECT name FROM category_aliases WHERE category_id=$id ORDER BY name", ("$id", id));
        return record;
    }

    public NamedEntityDetail? GetNamedEntityDetail(string kind, long id, int worksLimit = 500)
    {
        EntityTable(kind);
        var entity = GetNamedEntity(kind, id);
        if (entity == null) return null;
        var query = kind switch
        {
            EntityCategory => new EntryQuery { CategoryId = id },
            EntitySeries => new EntryQuery { SeriesId = id },
            _ => new EntryQuery { PublisherId = id },
        };
        var search = Search(query, worksLimit, 0);
        double? avg = null;
        using (var conn = Open())
        {
            string sql = kind switch
            {
                EntityCategory => "SELECT AVG(e.rating) FROM entries e JOIN entry_categories ec ON ec.entry_id=e.id WHERE ec.category_id=$id AND e.rating IS NOT NULL",
                EntitySeries => "SELECT AVG(e.rating) FROM entries e WHERE e.series_id=$id AND e.rating IS NOT NULL",
                _ => "SELECT AVG(e.rating) FROM entries e WHERE e.publisher_id=$id AND e.rating IS NOT NULL",
            };
            object? v = Scalar(conn, null, sql, ("$id", id));
            if (v is not null and not DBNull) avg = Convert.ToDouble(v, CultureInfo.InvariantCulture);
        }
        return new NamedEntityDetail
        {
            Kind = kind,
            Id = entity.Id,
            Name = entity.Name,
            Description = entity.Description,
            Slug = entity.Slug,
            Aliases = entity.Aliases,
            EntryCount = search.TotalCount,
            AverageRating = avg,
            Entries = search.Entries,
        };
    }

    public void UpdateNamedEntity(string kind, long id, string name, string description)
        => UpdateNamedEntity(kind, id, name, description, []);

    public void UpdateNamedEntity(string kind, long id, string name, string description, IReadOnlyList<string> aliases)
    {
        string table = EntityTable(kind);
        name = (name ?? "").Trim();
        if (name.Length == 0) throw new InvalidOperationException(EntityLabel(kind) + "名称不能为空");
        description = (description ?? "").Trim();
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (ScalarLong(conn, tx, $"SELECT COUNT(*) FROM {table} WHERE id=$id", ("$id", id)) == 0)
            throw new InvalidOperationException(EntityLabel(kind) + "不存在或已被删除");
        if (ScalarLong(conn, tx, $"SELECT id FROM {table} WHERE name=$name AND id<>$id LIMIT 1", ("$name", name), ("$id", id)) is long other)
            throw new InvalidOperationException($"{EntityLabel(kind)}名称已存在（id={other}）：{name}");
        try
        {
            if (string.Equals(table, "categories", StringComparison.Ordinal))
            {
                string slug = UniqueCategorySlug(conn, tx, name, id);
                ExecTx(conn, tx,
                    "UPDATE categories SET name=$name, description=$description, slug=$slug, updated_at=$now WHERE id=$id",
                    ("$name", name), ("$description", description), ("$slug", slug), ("$now", NowIso()), ("$id", id));
                SetCategoryAliasesCore(conn, tx, id, name, aliases);
            }
            else
            {
                ExecTx(conn, tx, $"UPDATE {table} SET name=$name, description=$description WHERE id=$id",
                    ("$name", name), ("$description", description), ("$id", id));
            }
            var entryIds = kind switch
            {
                EntityCategory => QueryIds(conn, tx, "SELECT entry_id FROM entry_categories WHERE category_id=$id", ("$id", id)),
                EntitySeries => QueryIds(conn, tx, "SELECT id FROM entries WHERE series_id=$id", ("$id", id)),
                _ => QueryIds(conn, tx, "SELECT id FROM entries WHERE publisher_id=$id", ("$id", id)),
            };
            foreach (long entryId in entryIds)
                SyncFts(conn, tx, entryId);
            AddActivity(conn, tx, ActivityEdit, null, $"编辑{EntityLabel(kind)}：{name}");
            tx.Commit();
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            try
            {
                tx.Rollback();
            }
            catch
            {
                /* ignore */
            }
            throw new InvalidOperationException($"{EntityLabel(kind)}名称已存在：{name}", ex);
        }
    }

    public List<NamedEntityRecord> GetAllNamedEntities(string kind)
    {
        string table = EntityTable(kind);
        var list = new List<NamedEntityRecord>();
        using var conn = Open();
        bool isCategory = string.Equals(table, "categories", StringComparison.Ordinal);
        string select = isCategory
            ? "SELECT id, name, description, slug, merged_into_id FROM categories ORDER BY name COLLATE NOCASE, id"
            : $"SELECT id, name, description, '', NULL FROM {table} ORDER BY name COLLATE NOCASE, id";
        using (var cmd = Cmd(conn, null, select))
        using (var r = cmd.ExecuteReader())
        {
            while (r.Read())
            {
                list.Add(new NamedEntityRecord
                {
                    Id = r.GetInt64(0),
                    Name = r.GetString(1),
                    Description = r.GetString(2),
                    Slug = r.GetString(3),
                    MergedIntoId = r.IsDBNull(4) ? null : r.GetInt64(4),
                });
            }
        }
        if (isCategory)
        {
            var aliases = new Dictionary<long, List<string>>();
            using (var cmd = Cmd(conn, null, "SELECT category_id, name FROM category_aliases ORDER BY name"))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    long id = r.GetInt64(0);
                    if (!aliases.TryGetValue(id, out var names)) aliases[id] = names = new List<string>();
                    names.Add(r.GetString(1));
                }
            }
            foreach (var record in list)
                if (aliases.TryGetValue(record.Id, out var names)) record.Aliases = names;
        }
        return list;
    }

    private static List<long> QueryIds(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object Value)[] args)
    {
        var list = new List<long>();
        using var q = Cmd(conn, tx, sql, args);
        using var r = q.ExecuteReader();
        while (r.Read())
            list.Add(r.GetInt64(0));
        return list;
    }

    // ---------------------------------------------------------------- 主页

    public HomeSummary GetHomeSummary(int activityLimit = 20, int recentLimit = 8)
    {
        if (activityLimit < 0) activityLimit = 0;
        if (recentLimit < 0) recentLimit = 0;
        using var conn = Open();
        long total = 0;
        int online = 0, missing = 0, pending = 0, watched = 0, favorite = 0, rated = 0;
        double totalDuration = 0;
        long totalSize = 0;
        double? avgRating = null;
        using (var cmd = Cmd(conn, null,
            "SELECT COUNT(*), " +
            "COALESCE(SUM(CASE WHEN file_status='online' THEN 1 ELSE 0 END),0), " +
            "COALESCE(SUM(CASE WHEN file_status='missing' THEN 1 ELSE 0 END),0), " +
            "COALESCE(SUM(CASE WHEN file_status='pending' THEN 1 ELSE 0 END),0), " +
            "COALESCE(SUM(duration),0), COALESCE(SUM(file_size),0), " +
            "COALESCE(SUM(CASE WHEN watched<>0 THEN 1 ELSE 0 END),0), " +
            "COALESCE(SUM(CASE WHEN favorite<>0 THEN 1 ELSE 0 END),0), " +
            "COALESCE(SUM(CASE WHEN rating IS NOT NULL THEN 1 ELSE 0 END),0), AVG(rating) FROM entries"))
        using (var r = cmd.ExecuteReader())
        {
            if (r.Read())
            {
                total = r.GetInt64(0);
                online = r.GetInt32(1);
                missing = r.GetInt32(2);
                pending = r.GetInt32(3);
                totalDuration = r.GetDouble(4);
                totalSize = r.GetInt64(5);
                watched = r.GetInt32(6);
                favorite = r.GetInt32(7);
                rated = r.GetInt32(8);
                if (!r.IsDBNull(9)) avgRating = r.GetDouble(9);
            }
        }
        int Count(string sql)
        {
            object? v = Scalar(conn, null, sql);
            return v is null or DBNull ? 0 : Convert.ToInt32(v, CultureInfo.InvariantCulture);
        }
        var activities = new List<ActivityItem>();
        if (activityLimit > 0)
        {
            using var cmd = Cmd(conn, null,
                "SELECT id, kind, entry_id, summary, created_at FROM activities ORDER BY id DESC LIMIT $limit", ("$limit", activityLimit));
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                activities.Add(new ActivityItem
                {
                    Id = r.GetInt64(0),
                    Kind = r.GetString(1),
                    EntryId = r.IsDBNull(2) ? null : r.GetInt64(2),
                    Summary = r.GetString(3),
                    CreatedAt = r.GetString(4),
                });
            }
        }
        var recentEntries = new List<LibraryEntry>();
        if (recentLimit > 0)
        {
            using var cmd = Cmd(conn, null, "SELECT * FROM entries ORDER BY updated_at DESC, id DESC LIMIT $limit", ("$limit", recentLimit));
            recentEntries = ReadEntriesFromCommand(cmd);
            LoadRelations(conn, recentEntries);
        }
        return new HomeSummary
        {
            TotalEntries = total,
            OnlineCount = online,
            MissingCount = missing,
            PendingCount = pending,
            TotalDurationSeconds = totalDuration,
            TotalFileSize = totalSize,
            PeopleCount = Count("SELECT COUNT(*) FROM people"),
            ActorCount = Count($"SELECT COUNT(DISTINCT person_id) FROM entry_people WHERE role='{RoleActor}'"),
            DirectorCount = Count($"SELECT COUNT(DISTINCT person_id) FROM entry_people WHERE role='{RoleDirector}'"),
            CategoryCount = Count("SELECT COUNT(*) FROM categories"),
            SeriesCount = Count("SELECT COUNT(*) FROM series"),
            PublisherCount = Count("SELECT COUNT(*) FROM publishers"),
            WatchedCount = watched,
            FavoriteCount = favorite,
            RatedCount = rated,
            AverageRating = avgRating,
            RecentActivities = activities,
            RecentEntries = recentEntries,
        };
    }

    // ---------------------------------------------------------------- 图片资产

    public string AddEntryImage(long entryId, string sourceFilePath)
    {
        string asset = Assets.ImportFromFile(sourceFilePath);
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM entries WHERE id=$id", ("$id", entryId)) == 0)
            throw new InvalidOperationException("条目不存在或已被删除");
        if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM entry_images WHERE entry_id=$id", ("$id", entryId)) >= MaxEntryImages)
            throw new InvalidOperationException($"每条目最多 {MaxEntryImages} 张预览图，已达上限");
        if (ScalarLong(conn, tx, "SELECT 1 FROM entry_images WHERE entry_id=$id AND asset=$asset LIMIT 1", ("$id", entryId), ("$asset", asset)) == null)
        {
            int pos = Convert.ToInt32(Scalar(conn, tx,
                "SELECT COALESCE(MAX(position)+1, 0) FROM entry_images WHERE entry_id=$id", ("$id", entryId)), CultureInfo.InvariantCulture);
            ExecTx(conn, tx, "INSERT INTO entry_images(entry_id, asset, position) VALUES($id, $asset, $pos)",
                ("$id", entryId), ("$asset", asset), ("$pos", pos));
            AddActivity(conn, tx, ActivityEdit, entryId, "编辑元数据：添加预览图");
        }
        tx.Commit();
        return asset;
    }

    public void RemoveEntryImage(long entryId, string asset)
    {
        if (!AssetStore.IsValidAssetName(asset)) return;
        using (var conn = Open())
        using (var tx = conn.BeginTransaction())
        {
            ExecTx(conn, tx, "DELETE FROM entry_images WHERE entry_id=$id AND asset=$asset", ("$id", entryId), ("$asset", asset));
            tx.Commit();
        }
        DeleteAssetIfUnreferenced(asset);
    }

    public string SetPersonAvatar(long personId, string sourceFilePath)
    {
        string asset = Assets.ImportFromFile(sourceFilePath);
        string? old = null;
        using (var conn = Open())
        using (var tx = conn.BeginTransaction())
        {
            if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM people WHERE id=$id", ("$id", personId)) == 0)
                throw new InvalidOperationException("人员不存在或已被删除");
            old = QueryStrings(conn, tx, "SELECT asset FROM person_images WHERE person_id=$id AND kind='avatar' LIMIT 1", ("$id", personId)).FirstOrDefault();
            ExecTx(conn, tx, "DELETE FROM person_images WHERE person_id=$id AND kind='avatar'", ("$id", personId));
            ExecTx(conn, tx, "INSERT INTO person_images(person_id, asset, kind, position) VALUES($id, $asset, 'avatar', 0)",
                ("$id", personId), ("$asset", asset));
            AddActivity(conn, tx, ActivityEdit, null, "编辑人员：更新头像");
            tx.Commit();
        }
        if (old != null && old != asset) DeleteAssetIfUnreferenced(old);
        return asset;
    }

    public string AddPersonPhoto(long personId, string sourceFilePath)
    {
        string asset = Assets.ImportFromFile(sourceFilePath);
        using (var conn = Open())
        using (var tx = conn.BeginTransaction())
        {
            if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM people WHERE id=$id", ("$id", personId)) == 0)
                throw new InvalidOperationException("人员不存在或已被删除");
            if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM person_images WHERE person_id=$id AND kind='photo'", ("$id", personId)) >= MaxPersonPhotos)
                throw new InvalidOperationException($"每位人员最多 {MaxPersonPhotos} 张图片，已达上限");
            if (ScalarLong(conn, tx, "SELECT 1 FROM person_images WHERE person_id=$id AND asset=$asset LIMIT 1",
                    ("$id", personId), ("$asset", asset)) == null)
            {
                int pos = Convert.ToInt32(Scalar(conn, tx,
                    "SELECT COALESCE(MAX(position)+1, 0) FROM person_images WHERE person_id=$id AND kind='photo'", ("$id", personId)), CultureInfo.InvariantCulture);
                ExecTx(conn, tx, "INSERT INTO person_images(person_id, asset, kind, position) VALUES($id, $asset, 'photo', $pos)",
                    ("$id", personId), ("$asset", asset), ("$pos", pos));
                AddActivity(conn, tx, ActivityEdit, null, "编辑人员：添加图片");
            }
            tx.Commit();
        }
        return asset;
    }

    public void RemovePersonImage(long personId, string asset, bool avatar)
    {
        if (!AssetStore.IsValidAssetName(asset)) return;
        using (var conn = Open())
        using (var tx = conn.BeginTransaction())
        {
            ExecTx(conn, tx, "DELETE FROM person_images WHERE person_id=$id AND asset=$asset AND kind=$kind",
                ("$id", personId), ("$asset", asset), ("$kind", avatar ? "avatar" : "photo"));
            tx.Commit();
        }
        DeleteAssetIfUnreferenced(asset);
    }

    private void DeleteAssetIfUnreferenced(string? asset)
    {
        if (!AssetStore.IsValidAssetName(asset)) return;
        try
        {
            using var conn = Open();
            long refs = Convert.ToInt64(Scalar(conn, null,
                "SELECT (SELECT COUNT(*) FROM entry_images WHERE asset=$asset) + (SELECT COUNT(*) FROM person_images WHERE asset=$asset)",
                ("$asset", asset!)), CultureInfo.InvariantCulture);
            if (refs > 0) return;
            Assets.DeleteFile(asset!);
        }
        catch (Exception ex)
        {
            DiagLog.Write("asset cleanup failed: " + ex.Message);
        }
    }

    // ---------------------------------------------------------------- 导出自动入库

    public long? FindEntryIdByPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch
        {
            return null;
        }
        using var conn = Open();
        return ScalarLong(conn, null, "SELECT id FROM entries WHERE file_path=$path ORDER BY id ASC LIMIT 1", ("$path", full));
    }

    /// <summary>合并导出自动入库后回填继承元数据：标题追加后缀，继承演员/导演/类别/系列/出版商/备注，保留编号与评分等为空。</summary>
    public void InheritExportMetadata(long sourceEntryId, long newEntryId, string titleSuffix)
    {
        using var conn = Open();
        using var tx = conn.BeginTransaction();
        string srcTitle = "", srcCode = "", srcNotes = "";
        long? seriesId = null, publisherId = null;
        using (var q = Cmd(conn, tx,
            "SELECT title, code, notes, series_id, publisher_id FROM entries WHERE id=$id LIMIT 1", ("$id", sourceEntryId)))
        using (var r = q.ExecuteReader())
        {
            if (!r.Read()) throw new InvalidOperationException("来源条目不存在或已被删除");
            srcTitle = r.GetString(0);
            srcCode = r.GetString(1);
            srcNotes = r.GetString(2);
            seriesId = r.IsDBNull(3) ? null : r.GetInt64(3);
            publisherId = r.IsDBNull(4) ? null : r.GetInt64(4);
        }
        if (ScalarLong(conn, tx, "SELECT COUNT(*) FROM entries WHERE id=$id", ("$id", newEntryId)) == 0)
            throw new InvalidOperationException("新入库条目不存在或已被删除");
        string peopleSql = "SELECT p.name FROM entry_people ep JOIN people p ON p.id = ep.person_id WHERE ep.entry_id=$id AND ep.role=$role ORDER BY ep.position";
        var actors = QueryStrings(conn, tx, peopleSql, ("$id", sourceEntryId), ("$role", RoleActor));
        var directors = QueryStrings(conn, tx, peopleSql, ("$id", sourceEntryId), ("$role", RoleDirector));
        var categories = QueryStrings(conn, tx,
            "SELECT c.name FROM entry_categories ec JOIN categories c ON c.id = ec.category_id WHERE ec.entry_id=$id ORDER BY ec.position",
            ("$id", sourceEntryId));
        string baseTitle = DisplayTitle(srcTitle, srcCode);
        string newTitle = baseTitle.Length > 0 ? baseTitle + (titleSuffix ?? "") : "";
        ExecTx(conn, tx,
            "UPDATE entries SET title=$title, series_id=$seriesId, publisher_id=$publisherId, notes=$notes, " +
            "source_entry_id=$sourceId, title_is_placeholder=0, updated_at=$now WHERE id=$newId",
            ("$title", newTitle), ("$seriesId", seriesId is long sid ? sid : DBNull.Value),
            ("$publisherId", publisherId is long pid ? pid : DBNull.Value), ("$notes", srcNotes),
            ("$sourceId", sourceEntryId), ("$now", NowIso()), ("$newId", newEntryId));
        SyncAll(conn, tx, newEntryId, actors, directors, categories);
        tx.Commit();
    }

}
