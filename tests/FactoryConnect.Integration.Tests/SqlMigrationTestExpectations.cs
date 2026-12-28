namespace FactoryConnect.Integration.Tests;

internal static class SqlMigrationTestExpectations
{
    internal const int CurrentMigrationVersion = 72;
    internal const int CurrentOwnedTableCount = 88;
    internal static readonly int[] CurrentMigrationIds = Enumerable.Range(1, CurrentMigrationVersion).ToArray();
}
