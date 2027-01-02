using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace Scout.Core;

/// <summary>Keeps the statements of a repeated write compiled for as long as its
/// connection lives. Microsoft.Data.Sqlite compiles a command's SQL again for every
/// new command, which took longer than running it when a sweep writes the same few
/// statements once per file. A command is reused by its text, always with the same
/// parameter names in the same order; its reader must be closed before the next use.
/// Owned by one thread, and disposed before the connection.</summary>
internal sealed class ReusedCommands(SqliteConnection connection) : IDisposable
{
    readonly Dictionary<string, SqliteCommand> commands = new(StringComparer.Ordinal);

    public SqliteCommand Get(SqliteTransaction? transaction, string sql, params ReadOnlySpan<(string Name, object? Value)> values)
    {
        ref var command = ref CollectionsMarshal.GetValueRefOrAddDefault(commands, sql, out bool known);
        if (!known || command is null)
        {
            command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, _) in values)
            {
                command.Parameters.Add(new SqliteParameter { ParameterName = name });
            }
        }
        command.Transaction = transaction;
        for (int i = 0; i < values.Length; i++)
        {
            command.Parameters[i].Value = values[i].Value ?? DBNull.Value;
        }
        return command;
    }

    public void Dispose()
    {
        foreach (var command in commands.Values)
        {
            command.Dispose();
        }
        commands.Clear();
    }
}
