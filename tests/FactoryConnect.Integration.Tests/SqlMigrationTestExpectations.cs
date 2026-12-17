namespace FactoryConnect.Integration.Tests;

internal static class SqlMigrationTestExpectations
{
    internal const int CurrentMigrationVersion = 64;
    internal const int CurrentOwnedTableCount = 81;
    internal static readonly int[] CurrentMigrationIds = Enumerable.Range(1, CurrentMigrationVersion).ToArray();
}
