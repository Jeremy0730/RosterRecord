namespace RosterRecord.Data
{
    public static class Constants
    {
        public const string DatabaseFilename = "AppSQLite.db3";

        public static string DatabaseFilePath =>
            Path.Combine(FileSystem.AppDataDirectory, DatabaseFilename);

        public static string DatabasePath =>
            $"Data Source={DatabaseFilePath}";
    }
}