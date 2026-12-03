using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using RosterRecord.Models;
using RosterRecord.Services;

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
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var all = await ListAsync();
        return EmployeeNameMatching.FindBestMatch(all, e => e.Name, name);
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
        if (string.IsNullOrWhiteSpace(name))
            return;

        // Always store first name only ("Alisa AI" → "Alisa").
        var normalized = EmployeeNameMatching.NormalizeRecognizedName(name);
        if (string.IsNullOrWhiteSpace(normalized))
            return;

        var existing = await GetByNameAsync(normalized);
        if (existing is not null)
        {
            var preferred = EmployeeNameMatching.PreferCanonical(existing.Name, normalized);
            if (!preferred.Equals(existing.Name, StringComparison.Ordinal))
            {
                existing.Name = preferred;
                await SaveAsync(existing);
            }

            return;
        }

        await SaveAsync(new Employee { Name = normalized, HourlyWage = hourlyWage });
    }

    /// <summary>
    /// Collapse "Alisa" / "Alisa AI" into one first-name employee and reassign their shifts.
    /// </summary>
    public async Task<int> MergeDuplicateFirstNamesAsync()
    {
        var all = await ListAsync();
        var groups = all
            .GroupBy(e => EmployeeNameMatching.FirstNameKey(e.Name))
            .Where(g => !string.IsNullOrEmpty(g.Key))
            .ToList();

        var changed = 0;
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        foreach (var group in groups)
        {
            var members = group
                .OrderBy(e => e.Name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length)
                .ThenBy(e => e.Id)
                .ToList();
            var keeper = members[0];
            var firstName = EmployeeNameMatching.NormalizeRecognizedName(keeper.Name);
            if (string.IsNullOrWhiteSpace(firstName))
                continue;

            if (!keeper.Name.Equals(firstName, StringComparison.Ordinal))
            {
                var rename = connection.CreateCommand();
                rename.CommandText = "UPDATE Employee SET Name = @name WHERE Id = @id";
                rename.Parameters.AddWithValue("@name", firstName);
                rename.Parameters.AddWithValue("@id", keeper.Id);
                await rename.ExecuteNonQueryAsync();
                keeper.Name = firstName;
                changed++;
            }

            foreach (var dup in members.Skip(1))
            {
                var reassign = connection.CreateCommand();
                reassign.CommandText = """
                    UPDATE Shift
                    SET EmployeeId = @keeperId,
                        EmployeeName = @name
                    WHERE EmployeeId = @dupId;
                    """;
                reassign.Parameters.AddWithValue("@keeperId", keeper.Id);
                reassign.Parameters.AddWithValue("@name", firstName);
                reassign.Parameters.AddWithValue("@dupId", dup.Id);
                await reassign.ExecuteNonQueryAsync();

                var delete = connection.CreateCommand();
                delete.CommandText = "DELETE FROM Employee WHERE Id = @id";
                delete.Parameters.AddWithValue("@id", dup.Id);
                await delete.ExecuteNonQueryAsync();
                changed++;
            }
        }

        return changed;
    }
}
