namespace FactoryConnect.Integration.Tests;

internal static class SqlMigrationTestExpectations
{
    internal const int CurrentMigrationVersion = 70;
    internal const int CurrentOwnedTableCount = 86;
    internal static readonly int[] CurrentMigrationIds = Enumerable.Range(1, CurrentMigrationVersion).ToArray();
}
