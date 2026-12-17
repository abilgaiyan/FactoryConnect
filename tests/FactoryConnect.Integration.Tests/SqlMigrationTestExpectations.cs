namespace FactoryConnect.Integration.Tests;

internal static class SqlMigrationTestExpectations
{
    internal const int CurrentMigrationVersion = 66;
    internal const int CurrentOwnedTableCount = 83;
    internal static readonly int[] CurrentMigrationIds = Enumerable.Range(1, CurrentMigrationVersion).ToArray();
}
