using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using RosterRecord.Models;

namespace RosterRecord.Data;

public class ShiftRepository
{
    private bool _initialized;
    private readonly ILogger<ShiftRepository> _logger;

    public ShiftRepository(ILogger<ShiftRepository> logger) => _logger = logger;

    private async Task InitAsync()
    {
        if (_initialized) return;

        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS Shift (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                EmployeeId INTEGER NOT NULL,
                EmployeeName TEXT NOT NULL,
                Location TEXT NOT NULL DEFAULT '',
                Date TEXT NOT NULL,
                StartTime TEXT NOT NULL,
                EndTime TEXT NOT NULL,
                WeekStart TEXT NOT NULL,
                FOREIGN KEY (EmployeeId) REFERENCES Employee(Id)
            );
            CREATE INDEX IF NOT EXISTS IX_Shift_EmployeeWeek ON Shift (EmployeeId, WeekStart);
            """;
        await cmd.ExecuteNonQueryAsync();

        await EnsureLocationColumnAsync(connection);
        await EnsurePayColumnsAsync(connection);
        _initialized = true;
    }

    private static async Task EnsureLocationColumnAsync(SqliteConnection connection)
    {
        if (await HasColumnAsync(connection, "Location")) return;

        var alter = connection.CreateCommand();
        alter.CommandText = "ALTER TABLE Shift ADD COLUMN Location TEXT NOT NULL DEFAULT '';";
        await alter.ExecuteNonQueryAsync();
    }

    private static async Task EnsurePayColumnsAsync(SqliteConnection connection)
    {
        if (!await HasColumnAsync(connection, "HourlyWage"))
        {
            var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE Shift ADD COLUMN HourlyWage REAL NOT NULL DEFAULT 0;";
            await alter.ExecuteNonQueryAsync();
        }

        if (!await HasColumnAsync(connection, "PaidHours"))
        {
            var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE Shift ADD COLUMN PaidHours REAL NOT NULL DEFAULT 0;";
            await alter.ExecuteNonQueryAsync();
        }

        if (!await HasColumnAsync(connection, "Verified"))
        {
            var alter = connection.CreateCommand();
            alter.CommandText = "ALTER TABLE Shift ADD COLUMN Verified INTEGER NOT NULL DEFAULT 0;";
            await alter.ExecuteNonQueryAsync();
        }
    }

    private static async Task<bool> HasColumnAsync(SqliteConnection connection, string columnName)
    {
        var check = connection.CreateCommand();
        check.CommandText = "PRAGMA table_info(Shift);";
        await using var reader = await check.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (reader.GetString(1).Equals(columnName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    public async Task SaveShiftsAsync(IEnumerable<Shift> shifts)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        foreach (var shift in shifts)
        {
            var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Shift (EmployeeId, EmployeeName, Location, Date, StartTime, EndTime, WeekStart, HourlyWage, PaidHours, Verified)
                VALUES (@employeeId, @employeeName, @location, @date, @start, @end, @weekStart, @hourlyWage, @paidHours, @verified);
                """;
            BindShiftParams(cmd, shift);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    public async Task DeleteWeekAsync(int employeeId, DateTime weekStart, bool keepVerified = false)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            DELETE FROM Shift
            WHERE EmployeeId = @employeeId
              AND date(Date) >= date(@weekStart) AND date(Date) <= date(@weekEnd)
              AND (@keepVerified = 0 OR Verified = 0);
            """;
        cmd.Parameters.AddWithValue("@employeeId", employeeId);
        cmd.Parameters.AddWithValue("@weekStart", ToDateKey(weekStart));
        cmd.Parameters.AddWithValue("@weekEnd", ToDateKey(weekStart.AddDays(6)));
        cmd.Parameters.AddWithValue("@keepVerified", keepVerified ? 1 : 0);
        await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Deletes an employee's shifts whose date is within [start, end] (inclusive).</summary>
    public async Task DeleteRangeAsync(int employeeId, DateTime start, DateTime end, bool keepVerified = false)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            DELETE FROM Shift
            WHERE EmployeeId = @employeeId
              AND date(Date) >= date(@start)
              AND date(Date) <= date(@end)
              AND (@keepVerified = 0 OR Verified = 0);
            """;
        cmd.Parameters.AddWithValue("@employeeId", employeeId);
        cmd.Parameters.AddWithValue("@start", ToDateKey(start));
        cmd.Parameters.AddWithValue("@end", ToDateKey(end));
        cmd.Parameters.AddWithValue("@keepVerified", keepVerified ? 1 : 0);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task<Shift?> GetByIdAsync(int id)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, EmployeeId, EmployeeName, Location, Date, StartTime, EndTime, WeekStart, HourlyWage, PaidHours, Verified
            FROM Shift WHERE Id = @id;
            """;
        cmd.Parameters.AddWithValue("@id", id);
        var list = await ReadShiftsAsync(cmd);
        return list.FirstOrDefault();
    }

    public async Task DeleteByIdAsync(int id)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = "DELETE FROM Shift WHERE Id = @id";
        cmd.Parameters.AddWithValue("@id", id);
        await cmd.ExecuteNonQueryAsync();
    }

    public async Task UpsertAsync(Shift shift)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        if (shift.Id > 0)
        {
            var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE Shift
                SET EmployeeId = @employeeId,
                    EmployeeName = @employeeName,
                    Location = @location,
                    Date = @date,
                    StartTime = @start,
                    EndTime = @end,
                    WeekStart = @weekStart,
                    HourlyWage = @hourlyWage,
                    PaidHours = @paidHours,
                    Verified = @verified
                WHERE Id = @id;
                """;
            cmd.Parameters.AddWithValue("@id", shift.Id);
            BindShiftParams(cmd, shift);
            await cmd.ExecuteNonQueryAsync();
            return;
        }

        var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO Shift (EmployeeId, EmployeeName, Location, Date, StartTime, EndTime, WeekStart, HourlyWage, PaidHours, Verified)
            VALUES (@employeeId, @employeeName, @location, @date, @start, @end, @weekStart, @hourlyWage, @paidHours, @verified);
            SELECT last_insert_rowid();
            """;
        BindShiftParams(insert, shift);
        var newId = Convert.ToInt32(await insert.ExecuteScalarAsync());
        shift.Id = newId;
    }

    private static void BindShiftParams(SqliteCommand cmd, Shift shift)
    {
        cmd.Parameters.AddWithValue("@employeeId", shift.EmployeeId);
        cmd.Parameters.AddWithValue("@employeeName", shift.EmployeeName);
        cmd.Parameters.AddWithValue("@location", shift.Location ?? string.Empty);
        cmd.Parameters.AddWithValue("@date", ToDateKey(shift.Date));
        cmd.Parameters.AddWithValue("@start", shift.StartTime.ToString());
        cmd.Parameters.AddWithValue("@end", shift.EndTime.ToString());
        cmd.Parameters.AddWithValue("@weekStart", ToDateKey(shift.WeekStart));
        cmd.Parameters.AddWithValue("@hourlyWage", (double)shift.HourlyWage);
        cmd.Parameters.AddWithValue("@paidHours", shift.PaidHours);
        cmd.Parameters.AddWithValue("@verified", shift.IsVerified ? 1 : 0);
    }

    public async Task<List<Shift>> GetByEmployeeWeekAsync(int employeeId, DateTime weekStart)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, EmployeeId, EmployeeName, Location, Date, StartTime, EndTime, WeekStart, HourlyWage, PaidHours, Verified
            FROM Shift
            WHERE EmployeeId = @employeeId
              AND date(Date) >= date(@weekStart) AND date(Date) <= date(@weekEnd)
            ORDER BY Date, StartTime;
            """;
        cmd.Parameters.AddWithValue("@employeeId", employeeId);
        cmd.Parameters.AddWithValue("@weekStart", ToDateKey(weekStart));
        cmd.Parameters.AddWithValue("@weekEnd", ToDateKey(weekStart.AddDays(6)));

        return await ReadShiftsAsync(cmd);
    }

    public async Task<List<Shift>> GetUpcomingAsync(int employeeId, DateTime fromDate, int days = 14)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var toDate = fromDate.AddDays(days);
        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, EmployeeId, EmployeeName, Location, Date, StartTime, EndTime, WeekStart, HourlyWage, PaidHours, Verified
            FROM Shift
            WHERE EmployeeId = @employeeId
              AND date(Date) >= date(@fromDate)
              AND date(Date) <= date(@toDate)
            ORDER BY Date, StartTime;
            """;
        cmd.Parameters.AddWithValue("@employeeId", employeeId);
        cmd.Parameters.AddWithValue("@fromDate", ToDateKey(fromDate));
        cmd.Parameters.AddWithValue("@toDate", ToDateKey(toDate));

        return await ReadShiftsAsync(cmd);
    }

    public async Task<List<Shift>> GetByEmployeeRangeAsync(int employeeId, DateTime start, DateTime end)
    {
        await InitAsync();
        await using var connection = new SqliteConnection(Constants.DatabasePath);
        await connection.OpenAsync();

        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT Id, EmployeeId, EmployeeName, Location, Date, StartTime, EndTime, WeekStart, HourlyWage, PaidHours, Verified
            FROM Shift
            WHERE EmployeeId = @employeeId
              AND date(Date) >= date(@start)
              AND date(Date) <= date(@end)
            ORDER BY Date, StartTime;
            """;
        cmd.Parameters.AddWithValue("@employeeId", employeeId);
        cmd.Parameters.AddWithValue("@start", ToDateKey(start));
        cmd.Parameters.AddWithValue("@end", ToDateKey(end));

        return await ReadShiftsAsync(cmd);
    }

    private static string ToDateKey(DateTime date) => date.Date.ToString("yyyy-MM-dd");

    private static async Task<List<Shift>> ReadShiftsAsync(SqliteCommand cmd)
    {
        var list = new List<Shift>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new Shift
            {
                Id = reader.GetInt32(0),
                EmployeeId = reader.GetInt32(1),
                EmployeeName = reader.GetString(2),
                Location = reader.IsDBNull(3) ? string.Empty : reader.GetString(3),
                Date = DateTime.Parse(reader.GetString(4)).Date,
                StartTime = TimeSpan.Parse(reader.GetString(5)),
                EndTime = TimeSpan.Parse(reader.GetString(6)),
                WeekStart = DateTime.Parse(reader.GetString(7)).Date,
                HourlyWage = reader.FieldCount > 8 && !reader.IsDBNull(8) ? (decimal)reader.GetDouble(8) : 0,
                PaidHours = reader.FieldCount > 9 && !reader.IsDBNull(9) ? reader.GetDouble(9) : 0,
                IsVerified = reader.FieldCount > 10 && !reader.IsDBNull(10) && reader.GetInt64(10) != 0
            });
        }

        return list;
    }

    public void ResetInitialization() => _initialized = false;
}
