namespace RosterRecord.Models;

public class RosterBackupManifest
{
    public int FormatVersion { get; set; } = 1;
    public string AppId { get; set; } = "com.workingman.rosterrecord";
    public string ExportedAt { get; set; } = string.Empty;
    public string AppVersion { get; set; } = string.Empty;
}
