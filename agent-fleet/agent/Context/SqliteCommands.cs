using Microsoft.Data.Sqlite;

namespace AgentFleet;

/// <summary>
/// Runs a SQL statement with named parameters, on a connection or inside a transaction. Each call builds one
/// command, adds the parameters in the order given and disposes the command, so the store's methods state their
/// SQL and values and not the command plumbing around them.
/// </summary>
internal static class SqliteCommands
{
    /// <summary>Runs a statement that changes rows and returns the number of rows it changed.</summary>
    internal static int Execute(this SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Create(connection, null, sql, parameters);
        return command.ExecuteNonQuery();
    }

    /// <summary>Runs a statement that changes rows inside <paramref name="transaction"/>.</summary>
    internal static int Execute(this SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Create(transaction.Connection!, transaction, sql, parameters);
        return command.ExecuteNonQuery();
    }

    /// <summary>Runs a statement and returns the first column of its first row, or null when it returns no rows.</summary>
    internal static object? Scalar(this SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Create(connection, null, sql, parameters);
        return command.ExecuteScalar();
    }

    /// <summary>Runs a statement inside <paramref name="transaction"/> and returns the first column of its first row.</summary>
    internal static object? Scalar(this SqliteTransaction transaction, string sql, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Create(transaction.Connection!, transaction, sql, parameters);
        return command.ExecuteScalar();
    }

    /// <summary>Runs a query and maps each row it returns, in the order the database gives them.</summary>
    internal static List<T> Query<T>(this SqliteConnection connection, string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using SqliteCommand command = Create(connection, null, sql, parameters);
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    private static SqliteCommand Create(SqliteConnection connection, SqliteTransaction? transaction, string sql, (string Name, object? Value)[] parameters)
    {
        SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach ((string name, object? value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return command;
    }
}
