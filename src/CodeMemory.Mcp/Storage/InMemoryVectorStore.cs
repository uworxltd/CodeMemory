using Microsoft.Extensions.VectorData;
using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Linq.Expressions;
using System.Numerics;
using System.Numerics.Tensors;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Text;

namespace CodeMemory.Mcp.Storage;

file static class RecordLayout<TRecord>
    where TRecord : class
{
    static readonly HashSet<string> pooledNames = new(StringComparer.Ordinal)
    {
        "FilePath",
        "Language",
        "Kind",
        "RelationshipType"
    };

    public static readonly PropertyInfo Key = GetKey();
    public static readonly PropertyInfo? Vector = GetVector();
    public static readonly PropertyInfo[] Pooled = GetStrings(pooled: true);
    public static readonly PropertyInfo[] Utf8 = GetStrings(pooled: false);
    public static readonly PropertyInfo[] Scalars = GetScalars();

    public static bool IsPooled(string propertyName) => pooledNames.Contains(propertyName);

    static PropertyInfo GetKey()
    {
        foreach (var prop in typeof(TRecord).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetCustomAttribute<VectorStoreKeyAttribute>() is not null)
                return prop;
        }

        throw new InvalidOperationException(
            $"Type '{typeof(TRecord).FullName}' does not have a property marked with [VectorStoreKey].");
    }

    static PropertyInfo? GetVector()
    {
        foreach (var prop in typeof(TRecord).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetCustomAttribute<VectorStoreVectorAttribute>() is not null)
                return prop;
        }

        return null;
    }

    static PropertyInfo[] GetStrings(bool pooled)
    {
        var result = new List<PropertyInfo>();
        foreach (var prop in typeof(TRecord).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop == Key || prop == Vector || !prop.CanWrite || prop.PropertyType != typeof(string))
                continue;

            if (pooledNames.Contains(prop.Name) == pooled)
                result.Add(prop);
        }

        return result.ToArray();
    }

    static PropertyInfo[] GetScalars()
    {
        var result = new List<PropertyInfo>();
        foreach (var prop in typeof(TRecord).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop == Key || prop == Vector || !prop.CanWrite || prop.PropertyType == typeof(string))
                continue;

            result.Add(prop);
        }

        return result.ToArray();
    }
}

file sealed class ByteArrayComparer : IEqualityComparer<byte[]>
{
    public static readonly ByteArrayComparer Ordinal = new();

    public bool Equals(byte[]? x, byte[]? y)
    {
        if (ReferenceEquals(x, y))
            return true;

        if (x is null || y is null || x.Length != y.Length)
            return false;

        return x.AsSpan().SequenceEqual(y);
    }

    public int GetHashCode(byte[] obj)
    {
        var hash = new HashCode();
        hash.AddBytes(obj);
        return hash.ToHashCode();
    }
}

file sealed class Utf8Pool
{
    readonly Dictionary<byte[], int> index = new(ByteArrayComparer.Ordinal);
    readonly List<byte[]> values = [];

    public int Count => values.Count;

    public int Intern(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (index.TryGetValue(bytes, out var id))
            return id;

        id = values.Count;
        values.Add(bytes);
        index[bytes] = id;
        return id;
    }

    public string GetString(int id) => Encoding.UTF8.GetString(values[id]);

    public void Clear()
    {
        index.Clear();
        values.Clear();
    }
}

file sealed class StoredRow
{
    public int EmbeddingSlot = -1;
    public int[] PoolIds = [];
    public byte[]?[] Utf8 = [];
    public object?[] Scalars = [];
}

internal interface ICollectionProbe<TElement>
    where TElement : struct
{
    TElement[] EmbeddingBuffer { get; }
    int Dimension { get; }
    int LiveSlots { get; }
    int DistinctPooled(string propertyName);
}

/// <summary>
/// Thread-safe in-memory implementation of <see cref="VectorStore"/>.
/// </summary>
/// <remarks>
/// This implementation is intended for tests, demos, local development, and as
/// reference behavior for custom vector store providers. It is not durable across
/// process restarts.
/// </remarks>
internal class InMemoryVectorStore<T> : VectorStore
    where T : struct, IBinaryFloatingPointIeee754<T>
{
    readonly ConcurrentDictionary<string, object> collections = new(StringComparer.Ordinal);
    readonly object gate = new();

    /// <inheritdoc />
    [RequiresDynamicCode("This API requires dynamic code generation for schema discovery.")]
    [RequiresUnreferencedCode("This API uses reflection to discover VectorStore attributes on TRecord.")]
    public override VectorStoreCollection<TKey, TRecord> GetCollection<TKey, TRecord>(
        string name,
        VectorStoreCollectionDefinition? definition = null)
    {
        ArgumentNullException.ThrowIfNull(name);

        object? collection;
        lock (gate)
        {
            if (collections.TryGetValue(name, out collection))
            {
                if (collection is InMemoryVectorStoreCollection<TKey, TRecord, T> typed)
                    return typed;

                throw new VectorStoreException(
                    $"Collection '{name}' already exists with a different record type.");
            }

            var newCollection = new InMemoryVectorStoreCollection<TKey, TRecord, T>(name, definition);
            collections[name] = newCollection;
            return newCollection;
        }
    }

    /// <inheritdoc />
    public override VectorStoreCollection<object, Dictionary<string, object?>> GetDynamicCollection(
        string name,
        VectorStoreCollectionDefinition definition)
    {
        throw new NotSupportedException(
            "Dynamic collections are not supported. Use the typed GetCollection<TKey, TRecord>() instead.");
    }

    /// <inheritdoc />
    public override Task<bool> CollectionExistsAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(name);

        lock (gate)
        {
            return Task.FromResult(collections.ContainsKey(name));
        }
    }

    /// <inheritdoc />
    public override Task EnsureCollectionDeletedAsync(string name, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(name);

        lock (gate)
        {
            if (collections.TryRemove(name, out var existing))
                if (existing is IDisposable disposable)
                    disposable.Dispose();
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<string> ListCollectionNamesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        foreach (var name in collections.Keys)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return name;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        if (serviceType == typeof(VectorStore)
            || serviceType == typeof(InMemoryVectorStore<T>)
            || serviceType == GetType())
            return this;

        return null;
    }

    internal T[] EmbeddingBuffer(string collectionName) => Probe(collectionName).EmbeddingBuffer;

    internal int EmbeddingDimension(string collectionName) => Probe(collectionName).Dimension;

    internal int LiveEmbeddingSlots(string collectionName) => Probe(collectionName).LiveSlots;

    internal int DistinctPooledStrings(string collectionName, string propertyName)
        => Probe(collectionName).DistinctPooled(propertyName);

    ICollectionProbe<T> Probe(string collectionName)
    {
        ArgumentNullException.ThrowIfNull(collectionName);

        lock (gate)
        {
            if (collections.TryGetValue(collectionName, out var existing) && existing is ICollectionProbe<T> probe)
                return probe;
        }

        throw new InvalidOperationException($"Collection '{collectionName}' was not found.");
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (gate)
            {
                foreach (var value in collections.Values)
                    if (value is IDisposable disposable)
                        disposable.Dispose();

                collections.Clear();
            }
        }
    }
}

internal sealed class InMemoryVectorStore : InMemoryVectorStore<float>
{
}

file sealed class InMemoryVectorStoreCollection<TKey, TRecord, T> : VectorStoreCollection<TKey, TRecord>, ICollectionProbe<T>
    where TKey : notnull
    where TRecord : class
    where T : struct, IBinaryFloatingPointIeee754<T>
{
    readonly Dictionary<TKey, StoredRow> records = new();
    readonly Dictionary<string, Utf8Pool> pools = new(StringComparer.Ordinal);
    readonly Stack<int> freeSlots = new();
    readonly string name;
    readonly object sync = new();

    T[] buffer = [];
    int bufferGeneration;
    int publishedGeneration = -1;
    int dimension;
    int nextSlot;
    int liveSlots;
    volatile bool deleted;

    public InMemoryVectorStoreCollection(string name, VectorStoreCollectionDefinition? definition)
    {
        this.name = name ?? throw new ArgumentNullException(nameof(name));
        if (RecordLayout<TRecord>.Vector is not null)
            dimension = DimensionFrom(definition);

        foreach (var property in RecordLayout<TRecord>.Pooled)
            pools[property.Name] = new Utf8Pool();
    }

    public T[] EmbeddingBuffer
    {
        get
        {
            lock (sync)
                return buffer;
        }
    }

    public int Dimension
    {
        get
        {
            lock (sync)
                return dimension;
        }
    }

    public int LiveSlots
    {
        get
        {
            lock (sync)
                return liveSlots;
        }
    }

    /// <inheritdoc />
    public override string Name => name;

    public int DistinctPooled(string propertyName)
    {
        lock (sync)
        {
            if (!RecordLayout<TRecord>.IsPooled(propertyName))
                throw new InvalidOperationException($"'{propertyName}' is not a pooled field.");

            return pools.TryGetValue(propertyName, out var pool) ? pool.Count : 0;
        }
    }

    void checkNotDeleted()
    {
        if (deleted)
            throw new VectorStoreException($"Collection '{name}' has been deleted.")
            {
                CollectionName = name,
                OperationName = "write"
            };
    }

    static TKey extractKey(TRecord record)
    {
        var value = RecordLayout<TRecord>.Key.GetValue(record);
        return (TKey)value!;
    }

    static int DimensionFrom(VectorStoreCollectionDefinition? definition)
    {
        if (definition?.Properties is null)
            return 0;

        foreach (var property in definition.Properties)
        {
            if (property is VectorStoreVectorProperty vector && vector.Dimensions > 0)
                return vector.Dimensions;
        }

        return 0;
    }

    void write(TRecord record)
    {
        var key = extractKey(record);
        records.TryGetValue(key, out var existing);
        var oldSlot = existing?.EmbeddingSlot ?? -1;
        var row = new StoredRow
        {
            PoolIds = new int[RecordLayout<TRecord>.Pooled.Length]
        };
        for (var i = 0; i < RecordLayout<TRecord>.Pooled.Length; i++)
        {
            var value = RecordLayout<TRecord>.Pooled[i].GetValue(record) as string;
            row.PoolIds[i] = value is null ? -1 : pools[RecordLayout<TRecord>.Pooled[i].Name].Intern(value);
        }

        row.Utf8 = new byte[]?[RecordLayout<TRecord>.Utf8.Length];
        for (var i = 0; i < RecordLayout<TRecord>.Utf8.Length; i++)
        {
            var value = RecordLayout<TRecord>.Utf8[i].GetValue(record) as string;
            row.Utf8[i] = value is null ? null : Encoding.UTF8.GetBytes(value);
        }

        row.Scalars = new object?[RecordLayout<TRecord>.Scalars.Length];
        for (var i = 0; i < RecordLayout<TRecord>.Scalars.Length; i++)
            row.Scalars[i] = RecordLayout<TRecord>.Scalars[i].GetValue(record);

        if (RecordLayout<TRecord>.Vector is not null)
            row.EmbeddingSlot = storeVector(RecordLayout<TRecord>.Vector.GetValue(record), oldSlot);
        else
            row.EmbeddingSlot = -1;

        records[key] = row;
        if (oldSlot >= 0 && oldSlot != row.EmbeddingSlot)
            freeSlot(oldSlot);
    }

    int storeVector(object? value, int existingSlot)
    {
        if (value is not ReadOnlyMemory<float> source)
            return -1;

        if (source.Length == 0)
            return -2;

        if (dimension == 0)
            dimension = source.Length;
        else if (source.Length != dimension)
            throw new InvalidOperationException(
                $"Embedding length {source.Length} does not match collection dimension {dimension}.");

        var slot = existingSlot >= 0 ? existingSlot : allocateSlot();
        // A search publishes the current array. Copy before an in-place write so that search keeps a stable buffer.
        if (bufferGeneration == publishedGeneration && buffer.Length > 0)
        {
            var stable = new T[buffer.Length];
            buffer.AsSpan().CopyTo(stable);
            buffer = stable;
            bufferGeneration++;
        }

        var dest = buffer.AsSpan(slot * dimension, dimension);
        if (typeof(T) == typeof(float))
            source.Span.CopyTo(MemoryMarshal.Cast<T, float>(dest));
        else if (typeof(T) == typeof(BFloat16))
        {
            var narrow = MemoryMarshal.Cast<T, BFloat16>(dest);
            for (var i = 0; i < source.Length; i++)
                narrow[i] = BFloat16Bits.Narrow(source.Span[i]);
        }
        else
        {
            for (var i = 0; i < source.Length; i++)
                dest[i] = T.CreateTruncating(source.Span[i]);
        }

        return slot;
    }

    int allocateSlot()
    {
        var slot = freeSlots.Count > 0 ? freeSlots.Pop() : nextSlot++;
        ensureCapacity(slot + 1);
        liveSlots++;
        return slot;
    }

    void freeSlot(int slot)
    {
        if (slot < 0)
            return;

        freeSlots.Push(slot);
        liveSlots--;
    }

    void ensureCapacity(int slotCount)
    {
        var needed = checked(slotCount * dimension);
        if (buffer.Length >= needed)
            return;

        var newLen = buffer.Length == 0 ? Math.Max(needed, checked(dimension * 16)) : buffer.Length;
        while (newLen < needed)
            newLen = checked(newLen * 2);

        var next = new T[newLen];
        buffer.AsSpan().CopyTo(next);
        buffer = next;
        bufferGeneration++;
    }

    TRecord materialize(TKey key, StoredRow row)
    {
        var record = Activator.CreateInstance<TRecord>();
        RecordLayout<TRecord>.Key.SetValue(record, key);

        for (var i = 0; i < RecordLayout<TRecord>.Pooled.Length; i++)
        {
            var id = row.PoolIds[i];
            var value = id < 0 ? null : pools[RecordLayout<TRecord>.Pooled[i].Name].GetString(id);
            RecordLayout<TRecord>.Pooled[i].SetValue(record, value);
        }

        for (var i = 0; i < RecordLayout<TRecord>.Utf8.Length; i++)
        {
            var bytes = row.Utf8[i];
            RecordLayout<TRecord>.Utf8[i].SetValue(record, bytes is null ? null : Encoding.UTF8.GetString(bytes));
        }

        for (var i = 0; i < RecordLayout<TRecord>.Scalars.Length; i++)
            RecordLayout<TRecord>.Scalars[i].SetValue(record, row.Scalars[i]);

        if (RecordLayout<TRecord>.Vector is not null)
            setVector(RecordLayout<TRecord>.Vector, record, materializeVector(row.EmbeddingSlot));

        return record;
    }

    ReadOnlyMemory<float>? materializeVector(int slot)
    {
        if (slot == -1)
            return null;

        if (slot == -2)
            return ReadOnlyMemory<float>.Empty;

        var copy = new float[dimension];
        if (typeof(T) == typeof(float))
            MemoryMarshal.Cast<T, float>(buffer.AsSpan(slot * dimension, dimension)).CopyTo(copy);
        else if (typeof(T) == typeof(BFloat16))
            BFloat16Bits.Widen(MemoryMarshal.Cast<T, BFloat16>(buffer.AsSpan(slot * dimension, dimension)), copy);
        else
        {
            var source = buffer.AsSpan(slot * dimension, dimension);
            for (var i = 0; i < dimension; i++)
                copy[i] = float.CreateTruncating(source[i]);
        }

        return copy;
    }

    static void setVector(PropertyInfo property, TRecord record, ReadOnlyMemory<float>? value)
    {
        if (property.PropertyType == typeof(ReadOnlyMemory<float>))
            property.SetValue(record, value ?? ReadOnlyMemory<float>.Empty);
        else
            property.SetValue(record, value);
    }

    void remove(TKey key)
    {
        if (!records.TryGetValue(key, out var row))
            return;

        freeSlot(row.EmbeddingSlot);
        records.Remove(key);
    }

    /// <inheritdoc />
    public override Task UpsertAsync(TRecord record, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(record);
        lock (sync)
        {
            checkNotDeleted();
            write(record);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task UpsertAsync(IEnumerable<TRecord> records, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(records);
        lock (sync)
        {
            checkNotDeleted();
            foreach (var record in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ArgumentNullException.ThrowIfNull(record);
                write(record);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task<TRecord?> GetAsync(
        TKey key,
        RecordRetrievalOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
        {
            if (records.TryGetValue(key, out var row))
                return Task.FromResult<TRecord?>(materialize(key, row));
        }

        return Task.FromResult<TRecord?>(null);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(
        IEnumerable<TKey> keys,
        RecordRetrievalOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(keys);

        List<TRecord> found;
        lock (sync)
        {
            found = [];
            foreach (var key in keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (records.TryGetValue(key, out var row))
                    found.Add(materialize(key, row));
            }
        }

        foreach (var record in found)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return record;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<TRecord> GetAsync(
        Expression<Func<TRecord, bool>> filter,
        int top,
        FilteredRecordRetrievalOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(filter);

        var matched = new List<TRecord>();
        if (top > 0)
        {
            lock (sync)
            {
                var filterFunc = filter.Compile();
                var skip = options?.Skip ?? 0;
                var count = 0;
                foreach (var (key, row) in records)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var record = materialize(key, row);
                    if (!filterFunc(record))
                        continue;

                    if (skip > 0)
                    {
                        skip--;
                        continue;
                    }

                    matched.Add(record);
                    count++;
                    if (count >= top)
                        break;
                }
            }
        }

        foreach (var record in matched)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return record;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override Task DeleteAsync(TKey key, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
            remove(key);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task DeleteAsync(IEnumerable<TKey> keys, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentNullException.ThrowIfNull(keys);
        lock (sync)
        {
            foreach (var key in keys)
            {
                cancellationToken.ThrowIfCancellationRequested();
                remove(key);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async IAsyncEnumerable<VectorSearchResult<TRecord>> SearchAsync<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<TRecord>? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var results = search(searchValue, top, options, cancellationToken);
        foreach (var result in results)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return result;
        }

        await Task.CompletedTask.ConfigureAwait(false);
    }

    List<VectorSearchResult<TRecord>> search<TInput>(
        TInput searchValue,
        int top,
        VectorSearchOptions<TRecord>? options,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (top <= 0)
            return [];

        if (searchValue is ReadOnlyMemory<float> queryVector)
            return searchVectors(queryVector, top, options, cancellationToken);

        if (searchValue is string textQuery)
            return searchText(textQuery, top, options, cancellationToken);

        throw new VectorStoreException(
            $"Unsupported search input type '{typeof(TInput).FullName}'. " +
            "Supported types are string (text search) and ReadOnlyMemory<float> (vector search).");
    }

    List<VectorSearchResult<TRecord>> searchVectors(
        ReadOnlyMemory<float> queryVector,
        int top,
        VectorSearchOptions<TRecord>? options,
        CancellationToken cancellationToken)
    {
        var filterFunc = options?.Filter?.Compile();
        var scoreThreshold = options?.ScoreThreshold;
        var skip = options?.Skip ?? 0;
        T[] snapshot;
        int dim;

        if (filterFunc is null)
        {
            List<(TKey Key, int Slot)> candidates;
            lock (sync)
            {
                if (RecordLayout<TRecord>.Vector is null || dimension == 0 || queryVector.Length == 0 || queryVector.Length != dimension)
                    return [];

                publishedGeneration = bufferGeneration;
                snapshot = buffer;
                dim = dimension;
                candidates = new List<(TKey Key, int Slot)>(records.Count);
                foreach (var (key, row) in records)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (row.EmbeddingSlot < 0)
                        continue;

                    candidates.Add((key, row.EmbeddingSlot));
                }
            }

            var scored = new List<(TKey Key, double Score)>(candidates.Count);
            const int stackWidenDimensions = 1536;
            if (typeof(T) == typeof(float))
                scoreSlots(default);
            else if (dim <= stackWidenDimensions)
                scoreSlots(stackalloc float[dim]);
            else
            {
                var rented = ArrayPool<float>.Shared.Rent(dim);
                try
                {
                    scoreSlots(rented.AsSpan(0, dim));
                }
                finally
                {
                    ArrayPool<float>.Shared.Return(rented);
                }
            }

            scored.Sort((a, b) => b.Score.CompareTo(a.Score));

            var results = new List<VectorSearchResult<TRecord>>();
            lock (sync)
            {
                foreach (var (key, score) in scored)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (skip > 0)
                    {
                        skip--;
                        continue;
                    }

                    if (!records.TryGetValue(key, out var row))
                        continue;

                    results.Add(new VectorSearchResult<TRecord>(materialize(key, row), score));
                    if (results.Count >= top)
                        break;
                }
            }

            return results;

            void scoreSlots(Span<float> widened)
            {
                foreach (var (key, slot) in candidates)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var row = snapshot.AsSpan(slot * dim, dim);
                    double score;
                    if (typeof(T) == typeof(float))
                        score = TensorPrimitives.CosineSimilarity(queryVector.Span, MemoryMarshal.Cast<T, float>(row));
                    else if (typeof(T) == typeof(BFloat16))
                    {
                        BFloat16Bits.Widen(MemoryMarshal.Cast<T, BFloat16>(row), widened);
                        score = TensorPrimitives.CosineSimilarity(queryVector.Span, widened);
                    }
                    else
                    {
                        for (var i = 0; i < row.Length; i++)
                            widened[i] = float.CreateTruncating(row[i]);
                        score = TensorPrimitives.CosineSimilarity(queryVector.Span, widened);
                    }

                    if (double.IsNaN(score) || (scoreThreshold.HasValue && score < scoreThreshold.Value))
                        continue;

                    scored.Add((key, score));
                }
            }
        }

        List<(TRecord Record, int Slot)> filteredCandidates;
        lock (sync)
        {
            if (RecordLayout<TRecord>.Vector is null || dimension == 0 || queryVector.Length == 0 || queryVector.Length != dimension)
                return [];

            publishedGeneration = bufferGeneration;
            snapshot = buffer;
            dim = dimension;
            filteredCandidates = [];
            foreach (var (key, row) in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (row.EmbeddingSlot < 0)
                    continue;

                var record = materialize(key, row);
                if (!filterFunc(record))
                    continue;

                filteredCandidates.Add((record, row.EmbeddingSlot));
            }
        }

        var scoredFiltered = new List<(TRecord Record, double Score)>();
        const int stackWidenDimensionsFiltered = 1536;
        if (typeof(T) == typeof(float))
            scoreRows(default);
        else if (dim <= stackWidenDimensionsFiltered)
            scoreRows(stackalloc float[dim]);
        else
        {
            var rented = ArrayPool<float>.Shared.Rent(dim);
            try
            {
                scoreRows(rented.AsSpan(0, dim));
            }
            finally
            {
                ArrayPool<float>.Shared.Return(rented);
            }
        }

        scoredFiltered.Sort((a, b) => b.Score.CompareTo(a.Score));
        return take(scoredFiltered, skip, top, cancellationToken);

        void scoreRows(Span<float> widened)
        {
            foreach (var (record, slot) in filteredCandidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var row = snapshot.AsSpan(slot * dim, dim);
                double score;
                if (typeof(T) == typeof(float))
                    score = TensorPrimitives.CosineSimilarity(queryVector.Span, MemoryMarshal.Cast<T, float>(row));
                else if (typeof(T) == typeof(BFloat16))
                {
                    BFloat16Bits.Widen(MemoryMarshal.Cast<T, BFloat16>(row), widened);
                    score = TensorPrimitives.CosineSimilarity(queryVector.Span, widened);
                }
                else
                {
                    for (var i = 0; i < row.Length; i++)
                        widened[i] = float.CreateTruncating(row[i]);
                    score = TensorPrimitives.CosineSimilarity(queryVector.Span, widened);
                }

                if (double.IsNaN(score) || (scoreThreshold.HasValue && score < scoreThreshold.Value))
                    continue;

                scoredFiltered.Add((record, score));
            }
        }
    }

    List<VectorSearchResult<TRecord>> searchText(
        string textQuery,
        int top,
        VectorSearchOptions<TRecord>? options,
        CancellationToken cancellationToken)
    {
        var queryTerms = Tokenize(textQuery);
        if (queryTerms.Count == 0)
            return [];

        var textProperties = textPropertiesOf();
        if (textProperties.Count == 0)
            return [];

        var filterFunc = options?.Filter?.Compile();
        var scoreThreshold = options?.ScoreThreshold;
        var skip = options?.Skip ?? 0;
        List<TRecord> candidates;

        lock (sync)
        {
            candidates = [];
            foreach (var (key, row) in records)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var record = materialize(key, row);
                if (filterFunc is not null && !filterFunc(record))
                    continue;

                candidates.Add(record);
            }
        }

        var scored = new List<(TRecord Record, double Score)>();
        foreach (var record in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            double bestScore = 0;
            foreach (var textProp in textProperties)
            {
                var textValue = textProp.GetValue(record) as string;
                if (string.IsNullOrEmpty(textValue))
                    continue;

                var contentTerms = Tokenize(textValue);
                if (contentTerms.Count == 0)
                    continue;

                var overlap = queryTerms.Count(term => contentTerms.Contains(term));
                var lexicalScore = (double)overlap / queryTerms.Count;
                if (lexicalScore > bestScore)
                    bestScore = lexicalScore;
            }

            if (bestScore <= 0 || (scoreThreshold.HasValue && bestScore < scoreThreshold.Value))
                continue;

            scored.Add((record, bestScore));
        }

        scored.Sort((a, b) => b.Score.CompareTo(a.Score));
        return take(scored, skip, top, cancellationToken);
    }

    static List<PropertyInfo> textPropertiesOf()
    {
        var indexed = new List<PropertyInfo>();
        foreach (var prop in typeof(TRecord).GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var attr = prop.GetCustomAttribute<VectorStoreDataAttribute>();
            if (attr is not null && attr.IsFullTextIndexed && prop.PropertyType == typeof(string))
                indexed.Add(prop);
        }

        if (indexed.Count > 0)
            return indexed;

        var all = new List<PropertyInfo>();
        all.AddRange(RecordLayout<TRecord>.Pooled);
        all.AddRange(RecordLayout<TRecord>.Utf8);
        return all;
    }

    static List<VectorSearchResult<TRecord>> take(
        List<(TRecord Record, double Score)> scored,
        int skip,
        int top,
        CancellationToken cancellationToken)
    {
        var results = new List<VectorSearchResult<TRecord>>();
        foreach (var (record, score) in scored)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (skip > 0)
            {
                skip--;
                continue;
            }

            results.Add(new VectorSearchResult<TRecord>(record, score));
            if (results.Count >= top)
                break;
        }

        return results;
    }

    /// <inheritdoc />
    public override Task<bool> CollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(!deleted);
    }

    /// <inheritdoc />
    public override Task EnsureCollectionExistsAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task EnsureCollectionDeletedAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (sync)
            clear();

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);

        if (serviceType == typeof(InMemoryVectorStoreCollection<TKey, TRecord, T>))
            return this;

        if (serviceType == typeof(VectorStoreCollection<TKey, TRecord>))
            return this;

        if (serviceType == typeof(IVectorSearchable<TRecord>))
            return this;

        return null;
    }

    /// <inheritdoc />
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            lock (sync)
                clear();
        }
    }

    void clear()
    {
        records.Clear();
        freeSlots.Clear();
        foreach (var pool in pools.Values)
            pool.Clear();

        buffer = [];
        bufferGeneration++;
        publishedGeneration = -1;
        nextSlot = 0;
        liveSlots = 0;
        if (RecordLayout<TRecord>.Vector is null)
            dimension = 0;

        deleted = true;
    }

    static HashSet<string> Tokenize(string text)
    {
        var terms = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var start = -1;

        for (var i = 0; i <= text.Length; i++)
        {
            if (i < text.Length && char.IsLetterOrDigit(text[i]))
            {
                if (start < 0)
                    start = i;

                continue;
            }

            if (start < 0)
                continue;

            var token = text[start..i];
            if (token.Length > 1)
                terms.Add(token);

            start = -1;
        }

        return terms;
    }
}

file static class BFloat16Bits
{
    // Narrowing drops the low 16 bits. Search must not run in BFloat16.
    internal static BFloat16 Narrow(float value)
    {
        var bits = (ushort)(BitConverter.SingleToUInt32Bits(value) >> 16);
        return BitConverter.Int16BitsToBFloat16((short)bits);
    }

    internal static void Widen(ReadOnlySpan<BFloat16> source, Span<float> dest)
    {
        var bits = MemoryMarshal.Cast<BFloat16, ushort>(source);
        var i = 0;
        if (Vector128.IsHardwareAccelerated)
        {
            var limit = bits.Length & ~7;
            for (; i < limit; i += 8)
            {
                var packed = Vector128.Create(bits.Slice(i, 8));
                (Vector128<uint> lo, Vector128<uint> hi) = Vector128.Widen(packed);
                Vector128.ShiftLeft(lo, 16).AsSingle().CopyTo(dest.Slice(i, 4));
                Vector128.ShiftLeft(hi, 16).AsSingle().CopyTo(dest.Slice(i + 4, 4));
            }
        }

        for (; i < bits.Length; i++)
            dest[i] = BitConverter.UInt32BitsToSingle((uint)bits[i] << 16);
    }
}
