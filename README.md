# MongoLinqPadDriver

A **LINQPad 7/8 dynamic data context driver** for MongoDB that works like the built-in EF Core driver — connect, and it automatically samples your collections, infers CLR types, and gives you strongly-typed `IMongoQueryable<T>` properties with a schema explorer, IntelliSense, and `.Dump()`.

No model classes required.

---

## How it works

```
Connect to MongoDB
       │
       ▼
List all collections
       │
       ▼
Sample N documents per collection  ← configurable, default 200
       │
       ▼
Infer field names + CLR types      ← handles nested sub-documents recursively
       │
       ▼
Roslyn compiles a proxy assembly   ← one entity class per collection + TypedDataContext
       │
       ▼
LINQPad loads the assembly
 • Schema pane shows collections + fields
 • IntelliSense on entity properties
 • IMongoQueryable<T> per collection → full LINQ support
```

---

## Prerequisites

- **LINQPad 7 or 8** (Windows, x64)
- **.NET 8 SDK** (for building the driver)
- A reachable MongoDB instance (local or remote)

---

## Building

```powershell
# Standard release build → produces out/MongoLinqPadDriver.lpx6
.\scripts\Build-Lpx6.ps1

# Build AND install directly to your LINQPad drivers folder
.\scripts\Build-Lpx6.ps1 -InstallLocally
```

The build script:
1. `dotnet publish`es the driver targeting `win-x64` (framework-dependent; LINQPad provides the runtime).
2. Writes `header.xml` (the LINQPad driver manifest).
3. Zips the output into an `.lpx6` file.

---

## Installing in LINQPad

**Option A — From .lpx6 file (recommended for distribution)**
1. Open LINQPad → **Add connection**
2. Click **View more drivers...**
3. Click **Install driver from .LPX6 file...**
4. Select `out/MongoLinqPadDriver.lpx6`

**Option B — Direct folder copy (best for development)**
```powershell
.\build-scripts\Build-Lpx6.ps1 -InstallLocally
```
Or use the `Debug_Publish_To_LINQPad` build configuration in Visual Studio which publishes directly to the drivers folder on every build.

---

## Connecting

1. Click **Add connection** in LINQPad
2. Select **MongoDB (Dynamic)** from the driver list
3. Fill in the connection dialog:

| Field | Notes |
|---|---|
| Connection String | Full MongoDB URI, e.g. `mongodb://localhost:27017` or `mongodb+srv://...` |
| Database Name | The specific database to explore |
| Sample Size | Documents to sample per collection (10–1000). More = better type inference. |
| Infer Nested Types | Creates typed inner classes for sub-documents. Uncheck to use `BsonDocument`. |
| Exclude Collections | Comma-separated list of collections to skip (e.g. `audit_log,system.profile`) |

Click **Test Connection** to verify before saving.

---

## Writing queries

Once connected, LINQPad exposes a `TypedDataContext` as `this`. Each collection becomes a property:

```csharp
// LINQ — works exactly like EF Core
Users
    .Where(u => u.IsActive && u.Age > 25)
    .OrderBy(u => u.LastName)
    .Select(u => new { u.FirstName, u.LastName, u.Email })
    .Dump();

// Aggregation pipeline via LINQ
Orders
    .Where(o => o.Status == "Shipped")
    .GroupBy(o => o.CustomerId)
    .Select(g => new { CustomerId = g.Key, Total = g.Sum(o => o.Amount) })
    .OrderByDescending(x => x.Total)
    .Take(10)
    .Dump();

// Raw collection access (Builders<T>, etc.)
var filter = Builders<Users>.Filter.Gte(u => u.CreatedAt, DateTime.UtcNow.AddDays(-7));
UsersCollection.Find(filter).ToList().Dump();

// Ad-hoc BsonDocument query for when you want raw access
RawCollection("some_collection")
    .Find(new BsonDocument("status", "active"))
    .Limit(20)
    .ToList()
    .Dump();

// Access the database directly
Database.ListCollectionNames().ToList().Dump();
```

### Namespaces pre-imported

The driver automatically imports these in every query:
- `MongoDB.Driver`
- `MongoDB.Driver.Linq`
- `MongoDB.Bson`
- `MongoDB.Bson.Serialization.Attributes`
- `System.Linq`
- `System.Collections.Generic`

---

## Type inference rules

| MongoDB BSON type | Inferred C# type |
|---|---|
| String | `string` |
| Int32 | `int?` |
| Int64 | `long?` |
| Double | `double?` |
| Decimal128 | `decimal?` |
| Boolean | `bool?` |
| Date | `DateTime?` |
| ObjectId | `string` |
| Binary | `byte[]` |
| UUID | `Guid?` |
| Array of documents | `List<NestedClass>` |
| Array of scalars | `List<object>` |
| Sub-document | Inner class (when Infer Nested Types is on) |
| Mixed / unknown | `object` |

**All value types are emitted as nullable** (`int?`, `DateTime?`, etc.) because MongoDB documents are schemaless — a field may be absent in some documents.

When a field has inconsistent types across sampled documents (e.g. sometimes `string`, sometimes `int`), it falls back to `object`.

---

### Schema not picking up a new field?

Either:
- Increase the **Sample Size** — the field may appear in fewer than your current sample count of documents.
- Right-click your connection in LINQPad and choose **Refresh** to re-run schema inference.

### Excluded collections

Large collections (millions of documents) still respect the sample size but the `$sample` aggregation stage can be slow on unindexed collections. Add them to **Exclude Collections** if you never need to query them.

### Schema overrides

When inference gets a type wrong (e.g. a sparsely-populated field sampled as `object`) or misses a field entirely, you can correct it with a JSON sidecar file without re-tuning the sample size.

**Setup:** in the connection dialog, fill in the **Schema Overrides File** path.  The file is re-applied automatically whenever you save it (its modification time is part of the cache key, so saving the file busts the cache on the next refresh).

**Format:**

```json
{
  "collectionName": {
    "fieldName":        "string",
    "nested.fieldName": "int",
    "__add": {
      "sparseName": "DateTime"
    }
  }
}
```

- Top-level keys are collection names.
- Plain keys override the inferred type of an existing field. Use dot-notation for nested fields (`address.zip`).
- `__add` adds fields that were never present in the sampled documents (or replaces an existing field if the name matches).

**Supported type names:** `string`, `int`, `long`, `double`, `decimal`, `bool`, `DateTime`, `Guid`, `byte[]`, `List<object>`, `object`

---

### LINQ limitations

The MongoDB LINQ3 provider (used by default) is much more capable than LINQ2 but still has gaps:

- **JOINs across collections** — not supported via LINQ. Use `RawCollection()` + a `$lookup` aggregation pipeline.
- **String functions** — `StartsWith`/`EndsWith`/`Contains` work; complex Regex must use `Builders<T>.Filter.Regex`.
- **Nested array element matching** — use `Builders<T>.Filter.ElemMatch` for complex array predicates.

When the LINQ provider can't translate an expression, it throws a `ExpressionNotSupportedException` at runtime. Switch to `AsEnumerable()` to pull data client-side first, or drop to the `Builders<T>` fluent API.

