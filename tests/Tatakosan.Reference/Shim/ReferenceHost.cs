using Microsoft.Azure.Cosmos.Table;

namespace Tatakosan
{
    public static class ReferenceHost
    {
        /// <summary>Clears the in-memory table store between golden-master runs.</summary>
        public static void Reset() => No2verse.AzureTable.Base.InMemoryTables.Reset();

        internal static void Seed(string table) => No2verse.AzureTable.Base.InMemoryTables.Create(table);
    }
}
