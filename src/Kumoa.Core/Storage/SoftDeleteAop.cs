using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using FreeSql;
using FreeSql.Aop;

namespace Kumoa.Core.Storage;

/// <summary>
/// FreeSql AOP based soft delete. Any <c>DELETE FROM</c> statement targeting a soft-delete table
/// is rewritten in <c>Aop.CommandBefore</c> into an <c>UPDATE ... SET IsDeleted = 1</c>, so rows
/// are never physically removed unless a caller explicitly enters a bypass scope (trash purge or
/// database compaction).
/// </summary>
internal sealed partial class SoftDeleteAop
{
    private sealed record SoftDeleteContext(bool Bypass, string BatchId, DateTime TimestampUtc);

    private readonly AsyncLocal<SoftDeleteContext?> _current = new();

    // Table name -> extra SET assignments applied by the rewritten UPDATE. The "active key"
    // columns back unique indexes that must only cover active rows, so they are cleared here.
    private static readonly Dictionary<string, string> TableSetClauses = new(StringComparer.OrdinalIgnoreCase)
    {
        ["kumoa_link"] =
            "\"IsDeleted\" = 1, \"DeletedAtUtc\" = @__kumoa_deleted_at, \"DeletedBatchId\" = @__kumoa_delete_batch, \"ActiveUrlKey\" = NULL",
        ["kumoa_folder"] =
            "\"IsDeleted\" = 1, \"DeletedAtUtc\" = @__kumoa_deleted_at, \"DeletedBatchId\" = @__kumoa_delete_batch, \"ActivePathKey\" = NULL",
        ["kumoa_virtual_folder"] =
            "\"IsDeleted\" = 1, \"DeletedAtUtc\" = @__kumoa_deleted_at, \"DeletedBatchId\" = @__kumoa_delete_batch, \"ActivePathKey\" = NULL",
        ["kumoa_sync_source"] =
            "\"IsDeleted\" = 1, \"DeletedAtUtc\" = @__kumoa_deleted_at, \"DeletedBatchId\" = @__kumoa_delete_batch",
        ["kumoa_sync_item"] =
            "\"IsDeleted\" = 1, \"DeletedAtUtc\" = @__kumoa_deleted_at, \"DeletedBatchId\" = @__kumoa_delete_batch",
    };

    private const string DeleteStatementPattern =
        @"^\s*DELETE\s+FROM\s+[""`\[]?(?<table>[A-Za-z0-9_]+)[""`\]]?(?<rest>\s+WHERE\b.*)?\s*$";

    [GeneratedRegex(DeleteStatementPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled)]
    private static partial Regex DeleteRegex();

    public void Attach(IFreeSql fsql)
    {
        fsql.Aop.CommandBefore += OnCommandBefore;
    }

    /// <summary>Starts a logical write operation: all soft deletes inside share one batch id and timestamp.</summary>
    public IDisposable BeginBatch()
    {
        var previous = _current.Value;
        _current.Value = new SoftDeleteContext(false, Guid.NewGuid().ToString("N"), DateTime.UtcNow);
        return new Scope(_current, previous);
    }

    /// <summary>Disables the interceptor so physical deletes (purge / compact / restore replace) can run.</summary>
    public IDisposable BeginBypass()
    {
        var previous = _current.Value;
        _current.Value = previous is null
            ? new SoftDeleteContext(true, Guid.NewGuid().ToString("N"), DateTime.UtcNow)
            : previous with { Bypass = true };
        return new Scope(_current, previous);
    }

    private void OnCommandBefore(object? sender, CommandBeforeEventArgs e)
    {
        var context = _current.Value;
        if (context is { Bypass: true })
            return;

        var command = e.Command;
        if (command is null || string.IsNullOrWhiteSpace(command.CommandText))
            return;

        var match = DeleteRegex().Match(command.CommandText);
        if (!match.Success)
            return;

        var table = match.Groups["table"].Value;
        if (!TableSetClauses.TryGetValue(table, out var setClause))
            return;

        var rest = match.Groups["rest"].Success ? match.Groups["rest"].Value.TrimEnd() : string.Empty;
        var whereClause = rest.Length == 0 ? " WHERE \"IsDeleted\" = 0" : rest;
        command.CommandText = $"UPDATE \"{table}\" SET {setClause}{whereClause}";

        var effective = context ?? new SoftDeleteContext(false, Guid.NewGuid().ToString("N"), DateTime.UtcNow);
        SetParameter(command, "@__kumoa_deleted_at", effective.TimestampUtc, DbType.DateTime);
        SetParameter(command, "@__kumoa_delete_batch", effective.BatchId, DbType.String);
    }

    private static void SetParameter(DbCommand command, string name, object value, DbType dbType)
    {
        if (command.Parameters.Contains(name))
        {
            var existing = command.Parameters[name];
            existing.Value = value;
            return;
        }

        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = dbType;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private sealed class Scope : IDisposable
    {
        private readonly AsyncLocal<SoftDeleteContext?> _target;
        private readonly SoftDeleteContext? _previous;
        private bool _disposed;

        public Scope(AsyncLocal<SoftDeleteContext?> target, SoftDeleteContext? previous)
        {
            _target = target;
            _previous = previous;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            _target.Value = _previous;
        }
    }
}
