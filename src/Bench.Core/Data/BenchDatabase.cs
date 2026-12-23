using System.Globalization;
using Microsoft.Data.Sqlite;

namespace Bench.Core.Data;

/// <summary>Opens the local database and applies schema migrations. Nothing in it ever leaves the PC.</summary>
public sealed class BenchDatabase
{
    private static int _initialized;

    private static readonly string[] Migrations =
    [
        """
        CREATE TABLE metrics (
            minute INTEGER PRIMARY KEY,
            cpu REAL NOT NULL,
            memory REAL NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE boots (
            time INTEGER PRIMARY KEY,
            total_ms REAL NOT NULL,
            main_ms REAL NOT NULL,
            post_ms REAL NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE settings (
            key TEXT PRIMARY KEY,
            value TEXT NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE actions (
            id TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            created INTEGER NOT NULL,
            subject TEXT NOT NULL,
            state TEXT NOT NULL,
            payload TEXT NOT NULL,
            bytes INTEGER NOT NULL DEFAULT 0,
            undo_until INTEGER
        ) WITHOUT ROWID;
        CREATE TABLE quarantine (
            action_id TEXT NOT NULL REFERENCES actions(id) ON DELETE CASCADE,
            stored_name TEXT NOT NULL,
            original_path TEXT NOT NULL,
            size INTEGER NOT NULL,
            PRIMARY KEY (action_id, stored_name)
        ) WITHOUT ROWID;
        """,
        """
        CREATE TABLE inventory (
            kind TEXT NOT NULL,
            id TEXT NOT NULL COLLATE NOCASE,
            name TEXT NOT NULL,
            version TEXT NOT NULL,
            location TEXT,
            PRIMARY KEY (kind, id)
        ) WITHOUT ROWID;
        CREATE TABLE inventory_checks (
            kind TEXT PRIMARY KEY,
            time INTEGER NOT NULL
        ) WITHOUT ROWID;
        CREATE TABLE changes (
            id INTEGER PRIMARY KEY,
            kind TEXT NOT NULL,
            type TEXT NOT NULL,
            name TEXT NOT NULL,
            old_version TEXT NOT NULL,
            new_version TEXT NOT NULL,
            since INTEGER NOT NULL,
            until INTEGER NOT NULL,
            location TEXT
        );
        CREATE INDEX changes_until ON changes (until);
        """,
        """
        CREATE TABLE records (
            id TEXT PRIMARY KEY,
            kind TEXT NOT NULL,
            time INTEGER NOT NULL,
            payload TEXT NOT NULL
        ) WITHOUT ROWID;
        CREATE INDEX records_kind ON records (kind, time);
        """,
    ];

    private readonly string _connectionString;

    public BenchDatabase(string path)
    {
        if (Interlocked.Exchange(ref _initialized, 1) == 0) SQLitePCL.Batteries_V2.Init();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, ForeignKeys = true, DefaultTimeout = 5 }.ToString();
        Migrate();
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    public int Execute(string sql, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        return Execute(connection, sql, parameters);
    }

    public static int Execute(SqliteConnection connection, string sql, params (string Name, object? Value)[] parameters)
    {
        using var command = Command(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string Name, object? Value)[] parameters)
    {
        using var connection = Open();
        using var command = Command(connection, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(map(reader));
        return rows;
    }

    private static SqliteCommand Command(SqliteConnection connection, string sql, (string Name, object? Value)[] parameters)
    {
        var command = connection.CreateCommand(); // picks up the connection's active transaction
        command.CommandText = sql;
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return command;
    }

    private void Migrate()
    {
        using var connection = Open();
        Execute(connection, "PRAGMA journal_mode = WAL;");
        int version;
        using (var read = Command(connection, "PRAGMA user_version;", []))
            version = Convert.ToInt32(read.ExecuteScalar(), CultureInfo.InvariantCulture);

        for (; version < Migrations.Length; version++)
        {
            using var transaction = connection.BeginTransaction();
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = Migrations[version] + $"PRAGMA user_version = {version + 1};";
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }
}
