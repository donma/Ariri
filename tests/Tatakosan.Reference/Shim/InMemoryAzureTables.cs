// In-memory stand-in for the No2verse.AzureTable + Microsoft.Azure.Cosmos.Table API surface that the
// unmodified Tatakosan source compiles against. It exists ONLY so the original controllers can run as
// a golden master in tests. It reproduces the observable semantics the controllers rely on:
//   * Operator.Update  == InsertOrReplace (all columns replaced)
//   * Operator.Delete  == no-op when the row is absent, throws when both keys are null
//   * Query.DataByPRKey on a missing table throws (Azure 404 TableNotFound)
//   * table names are stored lowercased
// It does NOT reproduce Azure error strings, ETag/optimistic concurrency or network behaviour.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace Microsoft.Azure.Cosmos.Table
{
    public enum EdmType { String, DateTime, Int32, Boolean, Double }

    public class OperationContext
    {
    }

    public class EntityProperty
    {
        public EntityProperty(string value)
        {
            StringValue = value;
            PropertyType = EdmType.String;
        }

        public string StringValue { get; }

        public DateTime? DateTime { get; set; }

        public EdmType PropertyType { get; set; }

        public object PropertyAsObject => StringValue;
    }

    public class TableEntity
    {
        public string PartitionKey { get; set; }
        public string RowKey { get; set; }
        public string ETag { get; set; }

        public virtual void ReadEntity(IDictionary<string, EntityProperty> properties, OperationContext operationContext)
        {
        }

        public virtual IDictionary<string, EntityProperty> WriteEntity(OperationContext operationContext) =>
            new Dictionary<string, EntityProperty>();
    }
}

namespace No2verse.AzureTable
{
    public class AzureStorageSettings
    {
        public string ConnectionString { get; set; }
    }
}

namespace No2verse.AzureTable.Base
{
    using Microsoft.Azure.Cosmos.Table;

    public class AzureTableRole
    {
        public AzureTableRole(string name, AzureStorageSettings settings)
        {
            Name = name;
            AZSettings = settings;
        }

        public string Name { get; }

        public AzureStorageSettings AZSettings { get; }
    }

    public class PRPair
    {
        public string PartitionKey { get; set; }
        public string RowKey { get; set; }
    }

    /// <summary>
    /// The real implementation adds Newtonsoft based serialization in ReadEntity/WriteEntity. With an
    /// in-memory store the entity object graph is preserved directly, so both overrides remain no-ops.
    /// </summary>
    public class DTableEntity : TableEntity
    {
        public override void ReadEntity(IDictionary<string, EntityProperty> properties, OperationContext operationContext)
        {
            base.ReadEntity(properties, operationContext);
        }

        public override IDictionary<string, EntityProperty> WriteEntity(OperationContext operationContext)
        {
            return base.WriteEntity(operationContext);
        }
    }

    /// <summary>Process-wide in-memory table store used by the golden master.</summary>
    public static class InMemoryTables
    {
        private static readonly ConcurrentDictionary<string, ConcurrentDictionary<string, TableEntity>> Tables =
            new(StringComparer.Ordinal);

        public static void Reset() => Tables.Clear();

        public static bool Exists(string table) => Tables.ContainsKey(table.ToLower());

        public static void Create(string table) => Tables.TryAdd(table.ToLower(), new ConcurrentDictionary<string, TableEntity>(StringComparer.Ordinal));

        public static ConcurrentDictionary<string, TableEntity> RequireTable(string table)
        {
            if (!Tables.TryGetValue(table.ToLower(), out var rows))
            {
                // Mirrors Azure Table Service: 404 TableNotFound.
                throw new InvalidOperationException(
                    $"The table specified does not exist. [Table={table}]");
            }

            return rows;
        }

        internal static string RowId(string pk, string rk) => pk + "\u0001" + rk;

        public static IReadOnlyCollection<TableEntity> Rows(string table) =>
            (IReadOnlyCollection<TableEntity>)RequireTable(table).Values;
    }
}

namespace No2verse.AzureTable.Collections
{
    using No2verse.AzureTable.Base;

    public class Operator
    {
        private readonly string _tableName;

        public Operator(AzureTableRole role, string tableName, bool isCreateIfNotExisted = false)
        {
            if (string.IsNullOrEmpty(tableName))
            {
                throw new ArgumentNullException("TableName cant be null.");
            }

            if (role == null)
            {
                throw new ArgumentNullException("AzureTableRole cant be null.");
            }

            TableName = tableName.ToLower();
            _tableName = tableName.ToLower();

            if (isCreateIfNotExisted)
            {
                InMemoryTables.Create(_tableName);
            }
        }

        public string TableName { get; set; }

        public Operator Update(DTableEntity data)
        {
            var rows = InMemoryTables.RequireTable(_tableName);
            rows[InMemoryTables.RowId(data.PartitionKey, data.RowKey)] = data;
            return this;
        }

        public bool Delete(string partitionKey, string rowKey)
        {
            if (string.IsNullOrEmpty(partitionKey) && string.IsNullOrEmpty(rowKey))
            {
                throw new ArgumentNullException("PK and RK cant be null both.");
            }

            var rows = InMemoryTables.RequireTable(_tableName);
            rows.TryRemove(InMemoryTables.RowId(partitionKey, rowKey), out _);
            return true;
        }

        public bool IsDataExist(string partitionKey, string rowKey)
        {
            var rows = InMemoryTables.RequireTable(_tableName);
            return rows.ContainsKey(InMemoryTables.RowId(partitionKey, rowKey));
        }
    }

    public class Query<T> where T : DTableEntity, new()
    {
        private readonly string _tableName;

        public Query(AzureTableRole role, string tableName, bool isCreateIfNotExisted = false)
        {
            if (string.IsNullOrEmpty(tableName))
            {
                throw new ArgumentNullException("TableName cant be null.");
            }

            if (role == null)
            {
                throw new ArgumentNullException("AzureTableRole cant be null.");
            }

            TableName = tableName.ToLower();
            _tableName = tableName.ToLower();

            if (isCreateIfNotExisted)
            {
                InMemoryTables.Create(_tableName);
            }
        }

        public string TableName { get; set; }

        public T DataByPRKey(string partitionKey, string rowKey)
        {
            var rows = InMemoryTables.RequireTable(_tableName);
            return rows.TryGetValue(InMemoryTables.RowId(partitionKey, rowKey), out var entity) ? entity as T : null;
        }

        public bool IsDataExist(string partitionKey, string rowKey) => DataByPRKey(partitionKey, rowKey) != null;

        public string[] AllPartitionKeys()
        {
            var rows = InMemoryTables.RequireTable(_tableName);
            return rows.Values.Select(x => x.PartitionKey).Distinct().ToArray();
        }
    }
}
