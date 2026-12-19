using System.Globalization;
using System.Text.Json;
using Kumoa.Core.Models;
using Kumoa.Core.Utilities;
using Microsoft.Data.Sqlite;

namespace Kumoa.Core.Storage;

/// <summary>SQLite-backed storage for links, their tags and analysis state.</summary>
public sealed class LinkRepository
{
    private const string LinkColumns = """
        Id, Url, NormalizedUrl, Title, Description, Summary, Category, FolderPath,
        SourceBrowser, SourceFile, Domain, IsFavorite, CreatedAtUtc, ImportedAtUtc,
        AnalysisStatus, AnalysisError, AnalyzedAtUtc, AnalysisProviderName, AnalysisModel,
        IsGitHub, GitHubOwner, GitHubRepo, GitHubDescription, GitHubStars, GitHubForks,
        GitHubLanguage, GitHubTopics, GitHubLicense, GitHubHomepage, GitHubDefaultBranch,
        GitHubHtmlUrl, GitHubArchived, GitHubSyncedAtUtc
        """;

    private readonly string _databasePath;
    private readonly string _connectionString;

    public LinkRepository(string databasePath)
    {
        _databasePath = databasePath;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared,
            ForeignKeys = true,
        }.ToString();
    }

    public string DatabasePath => _databasePath;

    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var directory = Path.GetDirectoryName(_databasePath);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;

            CREATE TABLE IF NOT EXISTS Links (
                Id TEXT PRIMARY KEY,
                Url TEXT NOT NULL,
                NormalizedUrl TEXT NOT NULL UNIQUE,
                Title TEXT NOT NULL DEFAULT '',
                Description TEXT NOT NULL DEFAULT '',
                Summary TEXT NOT NULL DEFAULT '',
                Category TEXT NOT NULL DEFAULT '',
                FolderPath TEXT NOT NULL DEFAULT '',
                SourceBrowser TEXT NOT NULL DEFAULT '',
                SourceFile TEXT NOT NULL DEFAULT '',
                Domain TEXT NOT NULL DEFAULT '',
                IsFavorite INTEGER NOT NULL DEFAULT 0,
                CreatedAtUtc TEXT NOT NULL,
                ImportedAtUtc TEXT NOT NULL,
                AnalysisStatus INTEGER NOT NULL DEFAULT 0,
                AnalysisError TEXT NOT NULL DEFAULT '',
                AnalyzedAtUtc TEXT NULL,
                AnalysisProviderName TEXT NOT NULL DEFAULT '',
                AnalysisModel TEXT NOT NULL DEFAULT '',
                IsGitHub INTEGER NOT NULL DEFAULT 0,
                GitHubOwner TEXT NOT NULL DEFAULT '',
                GitHubRepo TEXT NOT NULL DEFAULT '',
                GitHubDescription TEXT NOT NULL DEFAULT '',
                GitHubStars INTEGER NOT NULL DEFAULT 0,
                GitHubForks INTEGER NOT NULL DEFAULT 0,
                GitHubLanguage TEXT NOT NULL DEFAULT '',
                GitHubTopics TEXT NOT NULL DEFAULT '[]',
                GitHubLicense TEXT NOT NULL DEFAULT '',
                GitHubHomepage TEXT NOT NULL DEFAULT '',
                GitHubDefaultBranch TEXT NOT NULL DEFAULT '',
                GitHubHtmlUrl TEXT NOT NULL DEFAULT '',
                GitHubArchived INTEGER NOT NULL DEFAULT 0,
                GitHubSyncedAtUtc TEXT NULL
            );

            CREATE TABLE IF NOT EXISTS Tags (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL UNIQUE COLLATE NOCASE
            );

            CREATE TABLE IF NOT EXISTS LinkTags (
                LinkId TEXT NOT NULL,
                TagId INTEGER NOT NULL,
                Source TEXT NOT NULL,
                PRIMARY KEY (LinkId, TagId, Source),
                FOREIGN KEY (LinkId) REFERENCES Links(Id) ON DELETE CASCADE,
                FOREIGN KEY (TagId) REFERENCES Tags(Id) ON DELETE CASCADE
            );

            CREATE INDEX IF NOT EXISTS IX_Links_ImportedAt ON Links(ImportedAtUtc DESC);
            CREATE INDEX IF NOT EXISTS IX_Links_Folder ON Links(FolderPath);
            CREATE INDEX IF NOT EXISTS IX_LinkTags_Tag ON LinkTags(TagId);
            """;
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        // Crash recovery: no analysis is actually running when the app starts.
        await using var reset = connection.CreateCommand();
        reset.CommandText = "UPDATE Links SET AnalysisStatus = $new, AnalysisError = '' WHERE AnalysisStatus = $analyzing;";
        reset.Parameters.AddWithValue("$new", (int)AnalysisStatus.New);
        reset.Parameters.AddWithValue("$analyzing", (int)AnalysisStatus.Analyzing);
        await reset.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct)
    {
        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(ct).ConfigureAwait(false);
        await using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA foreign_keys = ON;";
        await pragma.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        return connection;
    }

    public async Task<IReadOnlyList<LinkRecord>> GetLinksAsync(CancellationToken ct = default)
    {
        var links = new List<LinkRecord>();
        var byId = new Dictionary<string, LinkRecord>(StringComparer.Ordinal);

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT {LinkColumns} FROM Links ORDER BY ImportedAtUtc DESC, CreatedAtUtc DESC;";
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                var link = ReadLink(reader);
                links.Add(link);
                byId[link.Id] = link;
            }
        }

        await using (var tagCommand = connection.CreateCommand())
        {
            tagCommand.CommandText = """
                SELECT DISTINCT lt.LinkId, t.Name
                FROM LinkTags lt
                INNER JOIN Tags t ON t.Id = lt.TagId
                ORDER BY t.Name COLLATE NOCASE;
                """;
            await using var reader = await tagCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                if (byId.TryGetValue(reader.GetString(0), out var link))
                    link.Tags.Add(reader.GetString(1));
            }
        }

        return links;
    }

    public async Task<LinkRecord?> GetLinkAsync(string id, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        LinkRecord? link = null;
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"SELECT {LinkColumns} FROM Links WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", id);
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            if (await reader.ReadAsync(ct).ConfigureAwait(false))
                link = ReadLink(reader);
        }

        if (link is null)
            return null;

        await using (var tagCommand = connection.CreateCommand())
        {
            tagCommand.CommandText = """
                SELECT DISTINCT t.Name FROM LinkTags lt
                INNER JOIN Tags t ON t.Id = lt.TagId
                WHERE lt.LinkId = $id
                ORDER BY t.Name COLLATE NOCASE;
                """;
            tagCommand.Parameters.AddWithValue("$id", id);
            await using var reader = await tagCommand.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
                link.Tags.Add(reader.GetString(0));
        }

        return link;
    }

    public async Task<bool> AddLinkAsync(LinkRecord link, IEnumerable<string>? tags = null, CancellationToken ct = default)
    {
        if (!UrlNormalizer.TryNormalize(link.Url, out var normalized, out var uri) || uri is null)
            throw new ArgumentException("A valid HTTP(S) URL is required.", nameof(link));

        link.Url = uri.ToString();
        link.NormalizedUrl = normalized;
        link.Domain = UrlNormalizer.GetDomain(link.Url);
        var tagList = TagNormalizer.Normalize(tags ?? link.Tags);

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            if (await ExistsAsync(connection, transaction, normalized, null, ct).ConfigureAwait(false))
            {
                await transaction.RollbackAsync(ct).ConfigureAwait(false);
                return false;
            }

            await InsertLinkAsync(connection, transaction, link, ct).ConfigureAwait(false);
            if (tagList.Count > 0)
                await ReplaceTagsCoreAsync(connection, transaction, link.Id, TagSources.Manual, tagList, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<ImportResult> ImportAsync(IReadOnlyList<BookmarkEntry> bookmarks, CancellationToken ct = default)
    {
        if (bookmarks.Count == 0)
            return new ImportResult(0, 0, 0);

        var added = 0;
        var skipped = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var now = DateTimeOffset.UtcNow;

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var bookmark in bookmarks)
            {
                ct.ThrowIfCancellationRequested();
                if (!UrlNormalizer.TryNormalize(bookmark.Url, out var normalized, out _))
                {
                    skipped++;
                    continue;
                }

                if (!seen.Add(normalized) || await ExistsAsync(connection, transaction, normalized, null, ct).ConfigureAwait(false))
                {
                    skipped++;
                    continue;
                }

                var link = LinkFactory.FromBookmark(bookmark);
                link.ImportedAtUtc = now;
                await InsertLinkAsync(connection, transaction, link, ct).ConfigureAwait(false);
                var tags = TagNormalizer.Normalize(bookmark.Tags);
                if (tags.Count > 0)
                    await ReplaceTagsCoreAsync(connection, transaction, link.Id, TagSources.Imported, tags, ct).ConfigureAwait(false);
                added++;
            }

            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        return new ImportResult(bookmarks.Count, added, skipped);
    }

    public async Task UpdateDetailsAsync(
        string id,
        string title,
        string url,
        string folderPath,
        string description,
        string summary,
        string category,
        IEnumerable<string> displayedTags,
        CancellationToken ct = default)
    {
        if (!UrlNormalizer.TryNormalize(url, out var normalized, out var uri) || uri is null)
            throw new ArgumentException("A valid HTTP(S) URL is required.", nameof(url));

        var isGitHubHost = GitHubUrl.IsGitHubHost(uri);
        var hasRepo = GitHubUrl.TryParseRepo(uri.ToString(), out var owner, out var repo);
        var domain = UrlNormalizer.GetDomain(uri.ToString());

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            if (await ExistsAsync(connection, transaction, normalized, id, ct).ConfigureAwait(false))
                throw new InvalidOperationException("DUPLICATE_URL");

            await using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE Links SET
                        Url = $url, NormalizedUrl = $normalized, Title = $title, FolderPath = $folder,
                        Description = $description, Summary = $summary, Category = $category, Domain = $domain,
                        IsGitHub = $isGitHub, GitHubOwner = $owner, GitHubRepo = $repo
                    WHERE Id = $id;
                    """;
                update.Parameters.AddWithValue("$url", uri.ToString());
                update.Parameters.AddWithValue("$normalized", normalized);
                update.Parameters.AddWithValue("$title", title.Trim());
                update.Parameters.AddWithValue("$folder", folderPath.Trim());
                update.Parameters.AddWithValue("$description", description.Trim());
                update.Parameters.AddWithValue("$summary", summary.Trim());
                update.Parameters.AddWithValue("$category", category.Trim());
                update.Parameters.AddWithValue("$domain", domain);
                update.Parameters.AddWithValue("$isGitHub", isGitHubHost ? 1 : 0);
                update.Parameters.AddWithValue("$owner", hasRepo ? owner : string.Empty);
                update.Parameters.AddWithValue("$repo", hasRepo ? repo : string.Empty);
                update.Parameters.AddWithValue("$id", id);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await using (var clear = connection.CreateCommand())
            {
                clear.Transaction = transaction;
                clear.CommandText = "DELETE FROM LinkTags WHERE LinkId = $id;";
                clear.Parameters.AddWithValue("$id", id);
                await clear.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            var tags = TagNormalizer.Normalize(displayedTags);
            if (tags.Count > 0)
                await ReplaceTagsCoreAsync(connection, transaction, id, TagSources.Manual, tags, ct).ConfigureAwait(false);

            await CleanupOrphanTagsAsync(connection, transaction, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw new InvalidOperationException("DUPLICATE_URL", ex);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task SetFavoriteAsync(string id, bool isFavorite, CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Links SET IsFavorite = $fav WHERE Id = $id;";
        command.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteLinksAsync(IEnumerable<string> ids, CancellationToken ct = default)
    {
        var idList = ids.Distinct(StringComparer.Ordinal).ToList();
        if (idList.Count == 0)
            return;

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var id in idList)
            {
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = "DELETE FROM Links WHERE Id = $id;";
                command.Parameters.AddWithValue("$id", id);
                await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await CleanupOrphanTagsAsync(connection, transaction, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task SetAnalysisStateAsync(string id, AnalysisStatus status, string error = "", CancellationToken ct = default)
    {
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Links SET AnalysisStatus = $status, AnalysisError = $error WHERE Id = $id;";
        command.Parameters.AddWithValue("$status", (int)status);
        command.Parameters.AddWithValue("$error", error);
        command.Parameters.AddWithValue("$id", id);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task UpdateAnalysisSuccessAsync(
        string linkId,
        string summary,
        string category,
        IEnumerable<string> llmTags,
        string providerName,
        string model,
        CancellationToken ct = default)
    {
        var tags = TagNormalizer.Normalize(llmTags);
        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE Links SET
                        Summary = $summary, Category = $category, AnalysisStatus = $status,
                        AnalysisError = '', AnalyzedAtUtc = $analyzedAt,
                        AnalysisProviderName = $provider, AnalysisModel = $model
                    WHERE Id = $id;
                    """;
                update.Parameters.AddWithValue("$summary", summary.Trim());
                update.Parameters.AddWithValue("$category", category.Trim());
                update.Parameters.AddWithValue("$status", (int)AnalysisStatus.Done);
                update.Parameters.AddWithValue("$analyzedAt", FormatDate(DateTimeOffset.UtcNow));
                update.Parameters.AddWithValue("$provider", providerName);
                update.Parameters.AddWithValue("$model", model);
                update.Parameters.AddWithValue("$id", linkId);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await ReplaceTagsCoreAsync(connection, transaction, linkId, TagSources.Llm, tags, ct).ConfigureAwait(false);
            await CleanupOrphanTagsAsync(connection, transaction, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task UpdateGitHubAsync(
        string linkId,
        GitHubRepoInfo info,
        IEnumerable<string>? extraTags = null,
        CancellationToken ct = default)
    {
        var topicsJson = JsonSerializer.Serialize(info.Topics);
        var ghTags = new List<string> { "github" };
        if (!string.IsNullOrWhiteSpace(info.Language))
            ghTags.Add(info.Language);
        ghTags.AddRange(info.Topics.Take(4));
        if (extraTags is not null)
            ghTags.AddRange(extraTags);

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var transaction = (SqliteTransaction)await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            await using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE Links SET
                        IsGitHub = 1, GitHubOwner = $owner, GitHubRepo = $repo, GitHubDescription = $description,
                        GitHubStars = $stars, GitHubForks = $forks, GitHubLanguage = $language,
                        GitHubTopics = $topics, GitHubLicense = $license, GitHubHomepage = $homepage,
                        GitHubDefaultBranch = $branch, GitHubHtmlUrl = $htmlUrl, GitHubArchived = $archived,
                        GitHubSyncedAtUtc = $syncedAt
                    WHERE Id = $id;
                    """;
                update.Parameters.AddWithValue("$owner", info.Owner);
                update.Parameters.AddWithValue("$repo", info.Name);
                update.Parameters.AddWithValue("$description", info.Description);
                update.Parameters.AddWithValue("$stars", info.Stars);
                update.Parameters.AddWithValue("$forks", info.Forks);
                update.Parameters.AddWithValue("$language", info.Language);
                update.Parameters.AddWithValue("$topics", topicsJson);
                update.Parameters.AddWithValue("$license", info.License);
                update.Parameters.AddWithValue("$homepage", info.Homepage);
                update.Parameters.AddWithValue("$branch", info.DefaultBranch);
                update.Parameters.AddWithValue("$htmlUrl", info.HtmlUrl);
                update.Parameters.AddWithValue("$archived", info.Archived ? 1 : 0);
                update.Parameters.AddWithValue("$syncedAt", FormatDate(DateTimeOffset.UtcNow));
                update.Parameters.AddWithValue("$id", linkId);
                await update.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }

            await ReplaceTagsCoreAsync(connection, transaction, linkId, TagSources.GitHub, TagNormalizer.Normalize(ghTags), ct).ConfigureAwait(false);
            await CleanupOrphanTagsAsync(connection, transaction, ct).ConfigureAwait(false);
            await transaction.CommitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task UpdateDescriptionIfEmptyAsync(string linkId, string description, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(description))
            return;

        await using var connection = await OpenAsync(ct).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Links SET Description = $description WHERE Id = $id AND Description = '';";
        command.Parameters.AddWithValue("$description", description.Trim());
        command.Parameters.AddWithValue("$id", linkId);
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<bool> ExistsAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string normalizedUrl,
        string? excludingId,
        CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = excludingId is null
            ? "SELECT 1 FROM Links WHERE NormalizedUrl = $url LIMIT 1;"
            : "SELECT 1 FROM Links WHERE NormalizedUrl = $url AND Id <> $id LIMIT 1;";
        command.Parameters.AddWithValue("$url", normalizedUrl);
        if (excludingId is not null)
            command.Parameters.AddWithValue("$id", excludingId);
        var result = await command.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is not null;
    }

    private static async Task InsertLinkAsync(SqliteConnection connection, SqliteTransaction transaction, LinkRecord link, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO Links (
                Id, Url, NormalizedUrl, Title, Description, Summary, Category, FolderPath,
                SourceBrowser, SourceFile, Domain, IsFavorite, CreatedAtUtc, ImportedAtUtc,
                AnalysisStatus, AnalysisError, AnalyzedAtUtc, AnalysisProviderName, AnalysisModel,
                IsGitHub, GitHubOwner, GitHubRepo, GitHubDescription, GitHubStars, GitHubForks,
                GitHubLanguage, GitHubTopics, GitHubLicense, GitHubHomepage, GitHubDefaultBranch,
                GitHubHtmlUrl, GitHubArchived, GitHubSyncedAtUtc)
            VALUES (
                $id, $url, $normalized, $title, $description, $summary, $category, $folder,
                $sourceBrowser, $sourceFile, $domain, $favorite, $createdAt, $importedAt,
                $analysisStatus, $analysisError, $analyzedAt, $providerName, $analysisModel,
                $isGitHub, $ghOwner, $ghRepo, $ghDescription, $ghStars, $ghForks,
                $ghLanguage, $ghTopics, $ghLicense, $ghHomepage, $ghBranch,
                $ghHtmlUrl, $ghArchived, $ghSyncedAt);
            """;
        command.Parameters.AddWithValue("$id", link.Id);
        command.Parameters.AddWithValue("$url", link.Url);
        command.Parameters.AddWithValue("$normalized", string.IsNullOrWhiteSpace(link.NormalizedUrl)
            ? UrlNormalizer.TryNormalize(link.Url, out var n, out _) ? n : link.Url
            : link.NormalizedUrl);
        command.Parameters.AddWithValue("$title", link.Title);
        command.Parameters.AddWithValue("$description", link.Description);
        command.Parameters.AddWithValue("$summary", link.Summary);
        command.Parameters.AddWithValue("$category", link.Category);
        command.Parameters.AddWithValue("$folder", link.FolderPath);
        command.Parameters.AddWithValue("$sourceBrowser", link.SourceBrowser);
        command.Parameters.AddWithValue("$sourceFile", link.SourceFile);
        command.Parameters.AddWithValue("$domain", string.IsNullOrWhiteSpace(link.Domain) ? UrlNormalizer.GetDomain(link.Url) : link.Domain);
        command.Parameters.AddWithValue("$favorite", link.IsFavorite ? 1 : 0);
        command.Parameters.AddWithValue("$createdAt", FormatDate(link.CreatedAtUtc));
        command.Parameters.AddWithValue("$importedAt", FormatDate(link.ImportedAtUtc));
        command.Parameters.AddWithValue("$analysisStatus", (int)link.AnalysisStatus);
        command.Parameters.AddWithValue("$analysisError", link.AnalysisError);
        command.Parameters.AddWithValue("$analyzedAt", link.AnalyzedAtUtc is null ? DBNull.Value : FormatDate(link.AnalyzedAtUtc.Value));
        command.Parameters.AddWithValue("$providerName", link.AnalysisProviderName);
        command.Parameters.AddWithValue("$analysisModel", link.AnalysisModel);
        command.Parameters.AddWithValue("$isGitHub", link.IsGitHub ? 1 : 0);
        command.Parameters.AddWithValue("$ghOwner", link.GitHubOwner);
        command.Parameters.AddWithValue("$ghRepo", link.GitHubRepo);
        command.Parameters.AddWithValue("$ghDescription", link.GitHubDescription);
        command.Parameters.AddWithValue("$ghStars", link.GitHubStars);
        command.Parameters.AddWithValue("$ghForks", link.GitHubForks);
        command.Parameters.AddWithValue("$ghLanguage", link.GitHubLanguage);
        command.Parameters.AddWithValue("$ghTopics", JsonSerializer.Serialize(link.GitHubTopics));
        command.Parameters.AddWithValue("$ghLicense", link.GitHubLicense);
        command.Parameters.AddWithValue("$ghHomepage", link.GitHubHomepage);
        command.Parameters.AddWithValue("$ghBranch", link.GitHubDefaultBranch);
        command.Parameters.AddWithValue("$ghHtmlUrl", link.GitHubHtmlUrl);
        command.Parameters.AddWithValue("$ghArchived", link.GitHubArchived ? 1 : 0);
        command.Parameters.AddWithValue("$ghSyncedAt", link.GitHubSyncedAtUtc is null ? DBNull.Value : FormatDate(link.GitHubSyncedAtUtc.Value));
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task ReplaceTagsCoreAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string linkId,
        string source,
        IReadOnlyList<string> tags,
        CancellationToken ct)
    {
        await using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = "DELETE FROM LinkTags WHERE LinkId = $id AND Source = $source;";
            delete.Parameters.AddWithValue("$id", linkId);
            delete.Parameters.AddWithValue("$source", source);
            await delete.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        foreach (var tag in tags)
        {
            var tagId = await EnsureTagIdAsync(connection, transaction, tag, ct).ConfigureAwait(false);
            await using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = "INSERT OR IGNORE INTO LinkTags (LinkId, TagId, Source) VALUES ($id, $tagId, $source);";
            insert.Parameters.AddWithValue("$id", linkId);
            insert.Parameters.AddWithValue("$tagId", tagId);
            insert.Parameters.AddWithValue("$source", source);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<long> EnsureTagIdAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string name,
        CancellationToken ct)
    {
        await using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = "INSERT INTO Tags (Name) VALUES ($name) ON CONFLICT(Name) DO NOTHING;";
            insert.Parameters.AddWithValue("$name", name);
            await insert.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await using var select = connection.CreateCommand();
        select.Transaction = transaction;
        select.CommandText = "SELECT Id FROM Tags WHERE Name = $name COLLATE NOCASE LIMIT 1;";
        select.Parameters.AddWithValue("$name", name);
        var result = await select.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    private static async Task CleanupOrphanTagsAsync(SqliteConnection connection, SqliteTransaction transaction, CancellationToken ct)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "DELETE FROM Tags WHERE Id NOT IN (SELECT DISTINCT TagId FROM LinkTags);";
        await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static LinkRecord ReadLink(SqliteDataReader reader)
    {
        var topicsJson = reader.GetString(26);
        List<string> topics;
        try
        {
            topics = JsonSerializer.Deserialize<List<string>>(topicsJson) ?? [];
        }
        catch (JsonException)
        {
            topics = [];
        }

        return new LinkRecord
        {
            Id = reader.GetString(0),
            Url = reader.GetString(1),
            NormalizedUrl = reader.GetString(2),
            Title = reader.GetString(3),
            Description = reader.GetString(4),
            Summary = reader.GetString(5),
            Category = reader.GetString(6),
            FolderPath = reader.GetString(7),
            SourceBrowser = reader.GetString(8),
            SourceFile = reader.GetString(9),
            Domain = reader.GetString(10),
            IsFavorite = reader.GetInt64(11) != 0,
            CreatedAtUtc = ParseDate(reader.GetString(12)) ?? DateTimeOffset.UtcNow,
            ImportedAtUtc = ParseDate(reader.GetString(13)) ?? DateTimeOffset.UtcNow,
            AnalysisStatus = (AnalysisStatus)reader.GetInt32(14),
            AnalysisError = reader.GetString(15),
            AnalyzedAtUtc = reader.IsDBNull(16) ? null : ParseDate(reader.GetString(16)),
            AnalysisProviderName = reader.GetString(17),
            AnalysisModel = reader.GetString(18),
            IsGitHub = reader.GetInt64(19) != 0,
            GitHubOwner = reader.GetString(20),
            GitHubRepo = reader.GetString(21),
            GitHubDescription = reader.GetString(22),
            GitHubStars = reader.GetInt32(23),
            GitHubForks = reader.GetInt32(24),
            GitHubLanguage = reader.GetString(25),
            GitHubTopics = topics,
            GitHubLicense = reader.GetString(27),
            GitHubHomepage = reader.GetString(28),
            GitHubDefaultBranch = reader.GetString(29),
            GitHubHtmlUrl = reader.GetString(30),
            GitHubArchived = reader.GetInt64(31) != 0,
            GitHubSyncedAtUtc = reader.IsDBNull(32) ? null : ParseDate(reader.GetString(32)),
        };
    }

    private static string FormatDate(DateTimeOffset value) => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseDate(string? value)
        => DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var result)
            ? result
            : null;
}
