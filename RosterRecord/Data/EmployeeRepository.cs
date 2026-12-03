using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using RosterRecord.Models;

namespace RosterRecord.Data;

public class EmployeeRepository
{
    private bool _initialized;
    private readonly ILogger<EmployeeRepository> _logger;

    public EmployeeRepository(ILogger<EmployeeRepository> logger) => _logger = logger;

    private async Task InitAsync()
    {
        if (_initialized) return;

        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Employee (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL UNIQUE,
                HourlyWage REAL NOT NULL DEFAULT 0
            );
            """;
        await cmd.ExecuteNonQueryAsync();
        _initialized = true;
    }

    public async Task<List<Employee>> ListAsync()
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, HourlyWage FROM Employee ORDER BY Name";
        var list = new List<Employee>();

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new Employee
            {
                Id = reader.GetInt32(0),
                Name = reader.GetString(1),
                HourlyWage = (decimal)reader.GetDouble(2)
            });
        }

        return list;
    }

    public async Task<Employee?> GetByNameAsync(string name)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT Id, Name, HourlyWage FROM Employee WHERE Name = @name";
        cmd.Parameters.AddWithValue("@name", name);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return null;

        return new Employee
        {
            Id = reader.GetInt32(0),
            Name = reader.GetString(1),
            HourlyWage = (decimal)reader.GetDouble(2)
        };
    }

    public async Task<int> SaveAsync(Employee employee)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        if (employee.Id == 0)
        {
            cmd.CommandText = """
                INSERT INTO Employee (Name, HourlyWage) VALUES (@name, @wage);
                SELECT last_insert_rowid();
                """;
        }
        else
        {
            cmd.CommandText = """
                UPDATE Employee SET Name = @name, HourlyWage = @wage WHERE Id = @id;
                SELECT @id;
                """;
            cmd.Parameters.AddWithValue("@id", employee.Id);
        }

        cmd.Parameters.AddWithValue("@name", employee.Name);
        cmd.Parameters.AddWithValue("@wage", (double)employee.HourlyWage);

        var result = await cmd.ExecuteScalarAsync();
        employee.Id = Convert.ToInt32(result);
        return employee.Id;
    }

    public void ResetInitialization() => _initialized = false;

    public async Task EnsureExistsAsync(string name, decimal hourlyWage)
    {
        var existing = await GetByNameAsync(name);
        if (existing is not null) return;

        await SaveAsync(new Employee { Name = name, HourlyWage = hourlyWage });
    }
}
