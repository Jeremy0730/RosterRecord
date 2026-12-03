using System.Globalization;
using ClosedXML.Excel;
using Microsoft.Data.Sqlite;

const string EmployeeName = "Jeremy";
const string DefaultExcelName = "工时记录.xlsx";
var DefaultDbNames = new[] { "AppSQLite.db3", "database.db3" };

var baseDir = AppContext.BaseDirectory;
var workDir = Directory.GetCurrentDirectory();

var excelPath = FindFile(workDir, DefaultExcelName)
                ?? FindSingleExcel(workDir)
                ?? FindFile(baseDir, DefaultExcelName);
var dbPath = DefaultDbNames.Select(name => FindFile(workDir, name)).FirstOrDefault(path => path is not null)
             ?? DefaultDbNames.Select(name => FindFile(baseDir, name)).FirstOrDefault(path => path is not null);

if (excelPath is null)
{
    Console.Error.WriteLine($"找不到 Excel 文件：{DefaultExcelName}");
    Console.Error.WriteLine($"请将文件放在当前目录：{workDir}");
    return 1;
}

if (dbPath is null)
{
    Console.Error.WriteLine($"找不到数据库文件：{string.Join(" 或 ", DefaultDbNames)}");
    Console.Error.WriteLine($"请将文件放在当前目录：{workDir}");
    return 1;
}

Console.WriteLine("RosterRecord Excel 导入工具");
Console.WriteLine($"Excel: {excelPath}");
Console.WriteLine($"数据库: {dbPath}");
Console.WriteLine($"员工: {EmployeeName}");
Console.WriteLine();

var rows = ExcelShiftParser.Parse(excelPath);
if (rows.Count == 0)
{
    Console.Error.WriteLine("Excel 中没有可导入的数据行。");
    return 1;
}

Console.WriteLine($"读取 {rows.Count} 条记录，日期范围 {rows.Min(r => r.Date):yyyy-MM-dd} ~ {rows.Max(r => r.Date):yyyy-MM-dd}");
Console.WriteLine("预览前 3 条：");
foreach (var preview in rows.Take(3))
{
    Console.WriteLine($"  {preview.Date:yyyy-MM-dd}  {preview.Location}  {preview.Start:hh\\:mm}-{preview.End:hh\\:mm}  {FormatHours(preview.PaidHours)}  ¥{preview.HourlyWage:F2}  → ¥{preview.Total:F2}");
}

Console.WriteLine();
Console.Write("确认导入? (Y/N): ");
var answer = Console.ReadLine()?.Trim();
if (!string.Equals(answer, "Y", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine("已取消。");
    return 0;
}

var importer = new ShiftImporter(dbPath);
var result = await importer.ImportAsync(EmployeeName, rows);

Console.WriteLine();
Console.WriteLine("导入完成");
Console.WriteLine($"  成功: {result.Inserted}");
Console.WriteLine($"  跳过(重复): {result.Skipped}");

if (result.Conflicts.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("以下记录因与数据库重复而跳过：");
    foreach (var conflict in result.Conflicts)
        Console.WriteLine($"  {conflict.Date:yyyy-MM-dd}  {conflict.Start:hh\\:mm}  {conflict.Location}");
}

if (result.Errors.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("以下行解析或写入失败：");
    foreach (var error in result.Errors)
        Console.WriteLine($"  {error}");
    return 1;
}

return 0;

static string? FindFile(string directory, string fileName)
{
    var direct = Path.Combine(directory, fileName);
    if (File.Exists(direct))
        return direct;

    return Directory.GetFiles(directory, fileName, SearchOption.TopDirectoryOnly).FirstOrDefault();
}

static string? FindSingleExcel(string directory)
{
    var files = Directory.GetFiles(directory, "*.xlsx", SearchOption.TopDirectoryOnly);
    return files.Length == 1 ? files[0] : null;
}

sealed record ParsedShiftRow(
    int SourceRow,
    DateTime Date,
    TimeSpan Start,
    TimeSpan End,
    double PaidHours,
    string Location,
    decimal HourlyWage,
    decimal Total);

static class ExcelShiftParser
{
    private static readonly Dictionary<string, string> LocationMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["cas"] = "Casuriana",
        ["gtw"] = "Gateway"
    };

    public static List<ParsedShiftRow> Parse(string path)
    {
        using var workbook = new XLWorkbook(path);
        var sheet = workbook.Worksheet(1);
        var results = new List<ParsedShiftRow>();

        foreach (var row in sheet.RowsUsed().Skip(1))
        {
            var parsed = ParseRow(row);
            if (parsed is not null)
                results.Add(parsed);
        }

        return results;
    }

    private static ParsedShiftRow? ParseRow(IXLRow row)
    {
        var cells = new List<string>(10);
        for (var col = 1; col <= 10; col++)
            cells.Add(ReadCell(row.Cell(col)));

        if (cells.Count < 8 || string.IsNullOrWhiteSpace(cells[0]))
            return null;

        if (!TryParseDate(row.Cell(1), cells[0], out var date))
            return null;

        if (IsWorkplaceCode(GetCell(cells, 6)) && GetCell(cells, 8) is not null)
            return BuildRow(row, date, cells, hoursIndex: 5, workplaceIndex: 6, salaryIndex: 8, totalIndex: 9);

        if (IsWorkplaceCode(GetCell(cells, 5)) && GetCell(cells, 7) is not null)
            return BuildRow(row, date, cells, hoursIndex: 4, workplaceIndex: 5, salaryIndex: 7, totalIndex: 8);

        return null;
    }

    private static string ReadCell(IXLCell cell)
    {
        if (cell.IsEmpty())
            return string.Empty;

        return cell.DataType switch
        {
            XLDataType.TimeSpan => cell.GetTimeSpan().TotalDays.ToString(CultureInfo.InvariantCulture),
            XLDataType.DateTime when cell.GetDateTime().TimeOfDay != TimeSpan.Zero
                && cell.GetDateTime().Date <= new DateTime(1900, 1, 2)
                => cell.GetDateTime().TimeOfDay.TotalDays.ToString(CultureInfo.InvariantCulture),
            XLDataType.DateTime => cell.GetDateTime().ToOADate().ToString(CultureInfo.InvariantCulture),
            XLDataType.Number => cell.GetDouble().ToString(CultureInfo.InvariantCulture),
            _ => cell.GetFormattedString().Trim()
        };
    }

    private static ParsedShiftRow? BuildRow(
        IXLRow row,
        DateTime date,
        IReadOnlyList<string> cells,
        int hoursIndex,
        int workplaceIndex,
        int salaryIndex,
        int totalIndex)
    {
        if (!TryParseTime(row.Cell(3), GetCell(cells, 2), out var start) ||
            !TryParseTime(row.Cell(4), GetCell(cells, 3), out var end))
            return null;

        var hoursText = GetCell(cells, hoursIndex);
        var workplaceCode = GetCell(cells, workplaceIndex);
        var salaryText = GetCell(cells, salaryIndex);
        var totalText = GetCell(cells, totalIndex);

        if (hoursText is null || workplaceCode is null || salaryText is null || totalText is null)
            return null;

        if (!TryParseHours(hoursText, out var paidHours))
            return null;

        if (!decimal.TryParse(salaryText, NumberStyles.Float, CultureInfo.InvariantCulture, out var hourlyWage))
            return null;

        if (!decimal.TryParse(totalText, NumberStyles.Float, CultureInfo.InvariantCulture, out var total))
            return null;

        var location = MapLocation(workplaceCode);
        return new ParsedShiftRow(row.RowNumber(), date.Date, start, end, paidHours, location, hourlyWage, total);
    }

    private static string MapLocation(string code) =>
        LocationMap.TryGetValue(code.Trim(), out var mapped) ? mapped : code.Trim();

    private static bool IsWorkplaceCode(string? value) =>
        value is not null && LocationMap.ContainsKey(value.Trim());

    private static string? GetCell(IReadOnlyList<string> cells, int index) =>
        index >= 0 && index < cells.Count && !string.IsNullOrWhiteSpace(cells[index]) ? cells[index] : null;

    private static bool TryParseDate(IXLCell cell, string text, out DateTime date)
    {
        if (cell.DataType == XLDataType.DateTime)
        {
            date = cell.GetDateTime().Date;
            return true;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var serial))
        {
            date = DateTime.FromOADate(serial);
            return true;
        }

        return DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);
    }

    private static bool TryParseTime(IXLCell cell, string? text, out TimeSpan time)
    {
        time = default;
        if (cell.DataType == XLDataType.TimeSpan)
        {
            time = cell.GetTimeSpan();
            return true;
        }

        if (cell.DataType == XLDataType.DateTime)
        {
            time = cell.GetDateTime().TimeOfDay;
            return true;
        }

        if (text is null)
            return false;

        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out time))
            return true;

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var fraction))
        {
            time = TimeSpan.FromDays(fraction);
            return true;
        }

        return false;
    }

    private static bool TryParseHours(string hoursText, out double paidHours)
    {
        paidHours = 0;
        var text = hoursText.Trim();
        var colon = text.IndexOf(':');
        if (colon < 0)
            colon = text.IndexOf('：');

        if (colon > 0)
        {
            if (int.TryParse(text[..colon], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours) &&
                int.TryParse(text[(colon + 1)..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes) &&
                hours >= 0 && minutes is >= 0 and < 60)
            {
                paidHours = hours + minutes / 60.0;
                return true;
            }

            return false;
        }

        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out paidHours)
               || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out paidHours);
    }

    private static string FormatHours(double hours)
    {
        var minutes = (int)Math.Round(Math.Max(0, hours) * 60.0, MidpointRounding.AwayFromZero);
        return $"{minutes / 60}:{minutes % 60:00}";
    }
}

sealed class ImportResult
{
    public int Inserted { get; set; }
    public int Skipped { get; set; }
    public List<ParsedShiftRow> Conflicts { get; } = [];
    public List<string> Errors { get; } = [];
}

sealed class ShiftImporter(string dbPath)
{
    public async Task<ImportResult> ImportAsync(string employeeName, IReadOnlyList<ParsedShiftRow> rows)
    {
        var result = new ImportResult();
        await using var connection = new SqliteConnection($"Data Source={dbPath}");
        await connection.OpenAsync();

        await EnsureSchemaAsync(connection);
        var employeeId = await GetOrCreateEmployeeAsync(connection, employeeName);

        foreach (var row in rows)
        {
            try
            {
                if (await ExistsAsync(connection, employeeId, row.Date, row.Start))
                {
                    result.Skipped++;
                    result.Conflicts.Add(row);
                    continue;
                }

                await InsertShiftAsync(connection, employeeId, employeeName, row);
                result.Inserted++;
            }
            catch (Exception ex)
            {
                result.Errors.Add($"第 {row.SourceRow} 行: {ex.Message}");
            }
        }

        return result;
    }

    private static async Task EnsureSchemaAsync(SqliteConnection connection)
    {
        var createEmployee = connection.CreateCommand();
        createEmployee.CommandText = """
            CREATE TABLE IF NOT EXISTS Employee (
                Id INTEGER PRIMARY KEY AUTOINCREMENT,
                Name TEXT NOT NULL UNIQUE,
                HourlyWage REAL NOT NULL DEFAULT 0
            );
            """;
        await createEmployee.ExecuteNonQueryAsync();

        var createShift = connection.CreateCommand();
        createShift.CommandText = """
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
            """;
        await createShift.ExecuteNonQueryAsync();

        await EnsureColumnAsync(connection, "Location", "ALTER TABLE Shift ADD COLUMN Location TEXT NOT NULL DEFAULT '';");
        await EnsureColumnAsync(connection, "HourlyWage", "ALTER TABLE Shift ADD COLUMN HourlyWage REAL NOT NULL DEFAULT 0;");
        await EnsureColumnAsync(connection, "PaidHours", "ALTER TABLE Shift ADD COLUMN PaidHours REAL NOT NULL DEFAULT 0;");
    }

    private static async Task EnsureColumnAsync(SqliteConnection connection, string columnName, string alterSql)
    {
        var check = connection.CreateCommand();
        check.CommandText = "PRAGMA table_info(Shift);";
        await using var reader = await check.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            if (reader.GetString(1).Equals(columnName, StringComparison.OrdinalIgnoreCase))
                return;
        }

        var alter = connection.CreateCommand();
        alter.CommandText = alterSql;
        await alter.ExecuteNonQueryAsync();
    }

    private static async Task<int> GetOrCreateEmployeeAsync(SqliteConnection connection, string employeeName)
    {
        var select = connection.CreateCommand();
        select.CommandText = "SELECT Id FROM Employee WHERE Name = @name COLLATE NOCASE;";
        select.Parameters.AddWithValue("@name", employeeName);
        var existing = await select.ExecuteScalarAsync();
        if (existing is not null)
            return Convert.ToInt32(existing);

        var insert = connection.CreateCommand();
        insert.CommandText = """
            INSERT INTO Employee (Name, HourlyWage) VALUES (@name, 0);
            SELECT last_insert_rowid();
            """;
        insert.Parameters.AddWithValue("@name", employeeName);
        return Convert.ToInt32(await insert.ExecuteScalarAsync());
    }

    private static async Task<bool> ExistsAsync(SqliteConnection connection, int employeeId, DateTime date, TimeSpan start)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(1)
            FROM Shift
            WHERE EmployeeId = @employeeId
              AND date(Date) = date(@date)
              AND StartTime = @start;
            """;
        cmd.Parameters.AddWithValue("@employeeId", employeeId);
        cmd.Parameters.AddWithValue("@date", date.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@start", start.ToString());
        var count = Convert.ToInt32(await cmd.ExecuteScalarAsync());
        return count > 0;
    }

    private static async Task InsertShiftAsync(SqliteConnection connection, int employeeId, string employeeName, ParsedShiftRow row)
    {
        var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO Shift (EmployeeId, EmployeeName, Location, Date, StartTime, EndTime, WeekStart, HourlyWage, PaidHours)
            VALUES (@employeeId, @employeeName, @location, @date, @start, @end, @weekStart, @hourlyWage, @paidHours);
            """;
        cmd.Parameters.AddWithValue("@employeeId", employeeId);
        cmd.Parameters.AddWithValue("@employeeName", employeeName);
        cmd.Parameters.AddWithValue("@location", row.Location);
        cmd.Parameters.AddWithValue("@date", row.Date.ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@start", row.Start.ToString());
        cmd.Parameters.AddWithValue("@end", row.End.ToString());
        cmd.Parameters.AddWithValue("@weekStart", GetWeekStart(row.Date).ToString("yyyy-MM-dd"));
        cmd.Parameters.AddWithValue("@hourlyWage", (double)row.HourlyWage);
        cmd.Parameters.AddWithValue("@paidHours", row.PaidHours);
        await cmd.ExecuteNonQueryAsync();
    }

    private static DateTime GetWeekStart(DateTime date)
    {
        var diff = ((int)date.DayOfWeek - (int)DayOfWeek.Monday + 7) % 7;
        return date.AddDays(-diff);
    }
}
