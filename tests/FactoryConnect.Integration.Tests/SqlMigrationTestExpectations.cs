namespace FactoryConnect.Integration.Tests;

internal static class SqlMigrationTestExpectations
{
    internal const int CurrentMigrationVersion = 65;
    internal const int CurrentOwnedTableCount = 82;
    internal static readonly int[] CurrentMigrationIds = Enumerable.Range(1, CurrentMigrationVersion).ToArray();
}
