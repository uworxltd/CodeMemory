using CodeMemory.Storage;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.VectorData;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace CodeMemory.Probes;

/// <summary>
/// Probe: A/B measure <c>InMemoryVectorStore&lt;float&gt;</c> vs <c>InMemoryVectorStore&lt;BFloat16&gt;</c>
/// on a realistic corpus from this repo (deterministic n-gram embeddings, 1536-dim).
///
/// Measures: embedding-buffer memory (packed + actual capacity), upsert/search/get latency + alloc,
/// and BFloat16 precision hit (top-k overlap + score delta) versus float.
///
/// Run:
///   dotnet run -c Release --project tests/CodeMemory.Probes -- float-vs-bf16 [repoRoot] [maxChunks]
/// </summary>
internal static class VectorStoreFloatVsBFloat16Probe
{
    const int Dimension = 1536;
    const int SearchTop = 10;
    const int WarmupIterations = 2;
    const int MeasuredIterations = 5;

    static readonly string[] DefaultQueries =
    [
        "InMemoryVectorStore",
        "SemanticSearchService",
        "IndexingEngine RunIndexingAsync",
        "BFloat16 Narrow Widen",
        "sql_query VECTOR_SEARCH",
        "FileWatcherService",
        "NgramEmbeddingGenerator embedding",
        "ChunkRecord Embedding vector",
        "SymbolRecord FullName",
        "TreeSitterSymbolExtractor",
        "StorageService upsert chunk",
        "relationship references calls"
    ];

    static readonly HashSet<string> ExcludedDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".codememory", ".memori", "bin", "obj", "node_modules", "artifacts", "dist", "target", "__pycache__", ".vs"
    };

    static readonly HashSet<string> SourceExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".md", ".json", ".csproj", ".props", ".targets", ".yml", ".yaml", ".xml", ".ts", ".js", ".py"
    };

    public static int Run(string[] args)
    {
        Console.WriteLine("=== InMemoryVectorStore float vs BFloat16 (A/B) ===");
        Console.WriteLine($"Runtime: {Environment.Version}");
        Console.WriteLine($"OS: {Environment.OSVersion}");
        Console.WriteLine($"GC: Server={System.Runtime.GCSettings.IsServerGC}, Latency={System.Runtime.GCSettings.LatencyMode}");
        Console.WriteLine($"Dimension: {Dimension}, SearchTop: {SearchTop}, Warmup: {WarmupIterations}, Measured: {MeasuredIterations}");
#if DEBUG
        Console.WriteLine("WARNING: DEBUG build - numbers are not meaningful. Run with: dotnet run -c Release --project tests/CodeMemory.Probes -- float-vs-bf16");
#endif
        Console.WriteLine();

        var repoRoot = ResolveRepoRoot(args.Length > 1 ? args[1] : null);
        var maxChunks = args.Length > 2 && int.TryParse(args[2], out var parsed) ? Math.Max(100, parsed) : 4000;

        Console.WriteLine($"Repo root: {repoRoot}");
        Console.WriteLine($"Max chunks: {maxChunks}");
        Console.WriteLine();

        var generator = CreateGenerator();
        var corpus = BuildCorpus(repoRoot, maxChunks);
        Console.WriteLine($"Corpus: {corpus.Count} chunks from repo source files");

        if (corpus.Count == 0)
        {
            Console.WriteLine("ERROR: no corpus chunks produced.");
            return 1;
        }

        Console.WriteLine("Embedding corpus (deterministic n-gram)...");
        var embedded = EmbedCorpus(generator, corpus);
        Console.WriteLine($"Embedded: {embedded.Count} records");

        var queries = DefaultQueries
            .Select(q => new QueryCase(q, EmbedOne(generator, q)))
            .ToList();
        Console.WriteLine($"Queries: {queries.Count} (fixed literal codebase terms)");
        Console.WriteLine();

        var floatResult = RunCase<float>("float", embedded, queries);
        Console.WriteLine();
        var bf16Result = RunCase<BFloat16>("BFloat16", embedded, queries);
        Console.WriteLine();

        PrintComparison(floatResult, bf16Result);
        Console.WriteLine();
        PrintQualityDelta(floatResult, bf16Result, queries);

        return 0;
    }

    static string ResolveRepoRoot(string? arg)
    {
        if (!string.IsNullOrWhiteSpace(arg))
            return Path.GetFullPath(arg);

        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CodeMemory.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    static List<ChunkSeed> BuildCorpus(string repoRoot, int maxChunks)
    {
        var files = Directory.EnumerateFiles(repoRoot, "*.*", SearchOption.AllDirectories)
            .Where(path => !IsExcluded(repoRoot, path))
            .Where(path => SourceExtensions.Contains(Path.GetExtension(path)))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new List<ChunkSeed>(capacity: Math.Min(maxChunks, files.Count * 2));
        var chunkIndex = 0;
        foreach (var file in files)
        {
            string text;
            try
            {
                var info = new FileInfo(file);
                if (info.Length > 512 * 1024) continue; // skip large/generated blobs
                text = File.ReadAllText(file);
            }
            catch
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(text)) continue;

            var rel = Path.GetRelativePath(repoRoot, file).Replace('\\', '/');
            var ext = Path.GetExtension(file);
            var language = LanguageForExtension(ext);
            var lines = text.Replace("\r\n", "\n").Split('\n');
            const int linesPerChunk = 80;
            for (var start = 0; start < lines.Length; start += linesPerChunk)
            {
                var end = Math.Min(lines.Length, start + linesPerChunk);
                var content = string.Join('\n', lines[start..end]).Trim();
                if (content.Length < 20) continue;

                result.Add(new ChunkSeed(
                    Id: $"probe:{chunkIndex++}",
                    FilePath: rel,
                    Content: content.Length > 4000 ? content[..4000] : content,
                    Language: language,
                    LineStart: start + 1,
                    LineEnd: end));

                if (result.Count >= maxChunks)
                    return result;
            }
        }

        return result;
    }

    static bool IsExcluded(string repoRoot, string path)
    {
        var rel = Path.GetRelativePath(repoRoot, path);
        var parts = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var part in parts)
        {
            if (ExcludedDirs.Contains(part)) return true;
        }
        return false;
    }

    static string LanguageForExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".cs" => "C#",
        ".md" => "Text",
        ".json" => "JSON",
        ".xml" or ".csproj" or ".props" or ".targets" => "XML",
        ".ts" => "TypeScript",
        ".js" => "JavaScript",
        ".py" => "Python",
        ".yml" or ".yaml" => "YAML",
        _ => "Text"
    };

    static IEmbeddingGenerator<string, Embedding<float>> CreateGenerator()
    {
        var asm = typeof(CodeMemory.Mcp.CodeMemoryMcpHostExtensions).Assembly;
        var ngramType = asm.GetType("CodeMemory.Mcp.Embeddings.NgramEmbeddingGenerator", throwOnError: true)!;
        var normalizerType = asm.GetType("CodeMemory.Mcp.Embeddings.NormalizingEmbeddingGenerator", throwOnError: true)!;
        var ngram = (IEmbeddingGenerator<string, Embedding<float>>)Activator.CreateInstance(ngramType, nonPublic: true)!;
        return (IEmbeddingGenerator<string, Embedding<float>>)Activator.CreateInstance(normalizerType, ngram)!;
    }

    static List<EmbeddedChunk> EmbedCorpus(IEmbeddingGenerator<string, Embedding<float>> generator, List<ChunkSeed> corpus)
    {
        var result = new List<EmbeddedChunk>(corpus.Count);
        foreach (var chunk in corpus)
        {
            var vector = EmbedOne(generator, chunk.Content);
            result.Add(new EmbeddedChunk(chunk, vector));
        }
        return result;
    }

    static ReadOnlyMemory<float> EmbedOne(IEmbeddingGenerator<string, Embedding<float>> generator, string text)
    {
        var generated = generator.GenerateAsync([text]).GetAwaiter().GetResult();
        return generated[0].Vector;
    }

    static CaseResult RunCase<T>(string label, List<EmbeddedChunk> corpus, List<QueryCase> queries)
        where T : struct, IBinaryFloatingPointIeee754<T>
    {
        Console.WriteLine($"--- {label} (T={typeof(T).Name}, sizeof={Unsafe.SizeOf<T>()} bytes/element) ---");

        // Upsert
        var upsertSamples = new List<double>();
        var upsertAlloc = new List<long>();
        for (var i = 0; i < WarmupIterations + MeasuredIterations; i++)
        {
            // fresh collection per measured upsert run to measure insert path honestly
            using var upsertStore = CreateStore<T>();
            var upsertCollection = upsertStore.GetCollection<string, ChunkRecord>("chunks");
            ForceGc();
            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            UpsertAll(upsertCollection, corpus);
            sw.Stop();
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();
            if (i >= WarmupIterations)
            {
                upsertSamples.Add(sw.Elapsed.TotalMilliseconds);
                upsertAlloc.Add(Math.Max(0, allocAfter - allocBefore));
            }
        }

        // Fresh store for search/get/memory measurements.
        using var store = CreateStore<T>();
        var collection = store.GetCollection<string, ChunkRecord>("chunks");
        UpsertAll(collection, corpus);
        var stats = GetBufferStats(store, "chunks");
        var packedBytes = (long)stats.LiveSlots * stats.Dimension * Unsafe.SizeOf<T>();
        var bufferBytes = (long)stats.BufferLength * Unsafe.SizeOf<T>();

        Console.WriteLine($"  records: {corpus.Count}, liveSlots: {stats.LiveSlots}, dimension: {stats.Dimension}");
        Console.WriteLine($"  packed embedding: {FormatBytes(packedBytes)} ({stats.LiveSlots} * {stats.Dimension} * {Unsafe.SizeOf<T>()}B)");
        Console.WriteLine($"  buffer capacity:  {FormatBytes(bufferBytes)} ({stats.BufferLength} elements, headroom {FormatBytes(bufferBytes - packedBytes)})");

        var upsertMedian = Median(upsertSamples);
        Console.WriteLine($"  upsert:  median {upsertMedian:F2} ms  min {upsertSamples.Min():F2}  max {upsertSamples.Max():F2}  ({corpus.Count / (upsertMedian / 1000.0):F0} rec/s)  alloc/run ~{FormatBytes((long)Median(upsertAlloc))}");

        // Search
        var searchSamples = new List<double>();
        var searchAlloc = new List<long>();
        // warmup
        for (var i = 0; i < WarmupIterations; i++)
            RunSearches(collection, queries);
        for (var i = 0; i < MeasuredIterations; i++)
        {
            ForceGc();
            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            RunSearches(collection, queries);
            sw.Stop();
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();
            searchSamples.Add(sw.Elapsed.TotalMilliseconds);
            searchAlloc.Add(Math.Max(0, allocAfter - allocBefore));
        }
        var searchMedian = Median(searchSamples);
        var totalQueries = queries.Count;
        Console.WriteLine($"  search:  median {searchMedian:F2} ms / {totalQueries} queries  ({totalQueries / (searchMedian / 1000.0):F0} q/s)  min {searchSamples.Min():F2}  max {searchSamples.Max():F2}  alloc/run ~{FormatBytes((long)Median(searchAlloc))}");

        // Pure cosine scan over raw buffer (no record materialization) - isolates widen-vs-float cost.
        var scanSamples = new List<double>();
        var buffer = GetBuffer(store, "chunks");
        for (var i = 0; i < WarmupIterations; i++)
            _ = PureScan<T>(buffer, stats.Dimension, stats.LiveSlots, queries);
        for (var i = 0; i < MeasuredIterations; i++)
        {
            var sw = Stopwatch.StartNew();
            _ = PureScan<T>(buffer, stats.Dimension, stats.LiveSlots, queries);
            sw.Stop();
            scanSamples.Add(sw.Elapsed.TotalMilliseconds);
        }
        var scanMedian = Median(scanSamples);
        Console.WriteLine($"  scan:    median {scanMedian:F2} ms / {totalQueries} queries  ({totalQueries / (scanMedian / 1000.0):F0} q/s)  min {scanSamples.Min():F2}  max {scanSamples.Max():F2}  (raw cosine, no materialization)");

        // Materialize/Get
        var getSamples = new List<double>();
        var getAlloc = new List<long>();
        var ids = corpus.Select(c => c.Seed.Id).ToList();
        for (var i = 0; i < WarmupIterations; i++)
            GetAll(collection, ids);
        for (var i = 0; i < MeasuredIterations; i++)
        {
            ForceGc();
            var allocBefore = GC.GetAllocatedBytesForCurrentThread();
            var sw = Stopwatch.StartNew();
            var got = GetAll(collection, ids);
            sw.Stop();
            var allocAfter = GC.GetAllocatedBytesForCurrentThread();
            if (got != corpus.Count)
                Console.WriteLine($"  WARNING: GetAsync returned {got}/{corpus.Count} records");
            getSamples.Add(sw.Elapsed.TotalMilliseconds);
            getAlloc.Add(Math.Max(0, allocAfter - allocBefore));
        }
        var getMedian = Median(getSamples);
        Console.WriteLine($"  get:     median {getMedian:F2} ms  ({corpus.Count / (getMedian / 1000.0):F0} rec/s)  min {getSamples.Min():F2}  max {getSamples.Max():F2}  alloc/run ~{FormatBytes((long)Median(getAlloc))}");

        // Capture per-query top results for quality comparison (separate pass, not timed).
        var perQuery = new Dictionary<string, List<ScoredHit>>(StringComparer.Ordinal);
        foreach (var q in queries)
        {
            var results = SearchOne(collection, q.Vector);
            perQuery[q.Text] = results;
        }

        return new CaseResult(
            Label: label,
            ElementSize: Unsafe.SizeOf<T>(),
            Dimension: stats.Dimension,
            LiveSlots: stats.LiveSlots,
            BufferLength: stats.BufferLength,
            PackedBytes: packedBytes,
            BufferBytes: bufferBytes,
            UpsertMedianMs: upsertMedian,
            SearchMedianMs: searchMedian,
            ScanMedianMs: scanMedian,
            GetMedianMs: getMedian,
            UpsertAllocBytes: (long)Median(upsertAlloc),
            SearchAllocBytes: (long)Median(searchAlloc),
            GetAllocBytes: (long)Median(getAlloc),
            PerQueryTop: perQuery);
    }

    static void UpsertAll(VectorStoreCollection<string, ChunkRecord> collection, List<EmbeddedChunk> corpus)
    {
        foreach (var item in corpus)
        {
            collection.UpsertAsync(new ChunkRecord
            {
                Id = item.Seed.Id,
                FilePath = item.Seed.FilePath,
                Content = item.Seed.Content,
                Language = item.Seed.Language,
                LineStart = item.Seed.LineStart,
                LineEnd = item.Seed.LineEnd,
                Embedding = item.Vector
            }).GetAwaiter().GetResult();
        }
    }

    static void RunSearches(VectorStoreCollection<string, ChunkRecord> collection, List<QueryCase> queries)
    {
        foreach (var q in queries)
            _ = SearchOne(collection, q.Vector);
    }

    static List<ScoredHit> SearchOne(VectorStoreCollection<string, ChunkRecord> collection, ReadOnlyMemory<float> vector)
    {
        var results = new List<ScoredHit>(SearchTop);
        var enumerator = collection.SearchAsync(vector, SearchTop).GetAsyncEnumerator();
        try
        {
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
            {
                var r = enumerator.Current;
                results.Add(new ScoredHit(r.Record.Id, r.Score ?? 0));
            }
        }
        finally
        {
            enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        return results;
    }

    static int GetAll(VectorStoreCollection<string, ChunkRecord> collection, List<string> ids)
    {
        var count = 0;
        var enumerator = collection.GetAsync(ids).GetAsyncEnumerator();
        try
        {
            while (enumerator.MoveNextAsync().AsTask().GetAwaiter().GetResult())
                count++;
        }
        finally
        {
            enumerator.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        return count;
    }

    static VectorStore CreateStore<T>() where T : struct, IBinaryFloatingPointIeee754<T>
    {
        var asm = typeof(CodeMemory.Mcp.CodeMemoryMcpHostExtensions).Assembly;
        var type = asm.GetType("CodeMemory.Mcp.Storage.InMemoryVectorStore`1", throwOnError: true)!
            .MakeGenericType(typeof(T));
        return (VectorStore)Activator.CreateInstance(type, nonPublic: true)!;
    }

    static (int Dimension, int LiveSlots, int BufferLength) GetBufferStats(VectorStore store, string collection)
    {
        var t = store.GetType();
        var dim = (int)t.GetMethod("EmbeddingDimension", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(store, [collection])!;
        var slots = (int)t.GetMethod("LiveEmbeddingSlots", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(store, [collection])!;
        var buf = (Array)t.GetMethod("EmbeddingBuffer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(store, [collection])!;
        return (dim, slots, buf.Length);
    }

    static Array GetBuffer(VectorStore store, string collection)
    {
        var t = store.GetType();
        return (Array)t.GetMethod("EmbeddingBuffer", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(store, [collection])!;
    }

    static double PureScan<T>(Array buffer, int dim, int liveSlots, List<QueryCase> queries)
        where T : struct, IBinaryFloatingPointIeee754<T>
    {
        var typed = (T[])buffer;
        Span<float> widened = stackalloc float[dim <= 2048 ? dim : 0];
        float[]? rented = null;
        if (typeof(T) != typeof(float) && dim > 2048)
        {
            rented = System.Buffers.ArrayPool<float>.Shared.Rent(dim);
            widened = rented.AsSpan(0, dim);
        }

        double checksum = 0;
        try
        {
            foreach (var q in queries)
            {
                double best = double.NegativeInfinity;
                for (var slot = 0; slot < liveSlots; slot++)
                {
                    var row = new ReadOnlySpan<T>(typed, slot * dim, dim);
                    double score;
                    if (typeof(T) == typeof(float))
                    {
                        score = System.Numerics.Tensors.TensorPrimitives.CosineSimilarity(q.Vector.Span, MemoryMarshal.Cast<T, float>(row));
                    }
                    else if (typeof(T) == typeof(BFloat16))
                    {
                        WidenBf16(MemoryMarshal.Cast<T, BFloat16>(row), widened);
                        score = System.Numerics.Tensors.TensorPrimitives.CosineSimilarity(q.Vector.Span, widened);
                    }
                    else
                    {
                        for (var i = 0; i < row.Length; i++) widened[i] = float.CreateTruncating(row[i]);
                        score = System.Numerics.Tensors.TensorPrimitives.CosineSimilarity(q.Vector.Span, widened);
                    }

                    if (score > best) best = score;
                }
                checksum += best;
            }
        }
        finally
        {
            if (rented is not null) System.Buffers.ArrayPool<float>.Shared.Return(rented);
        }

        return checksum;
    }

    static void WidenBf16(ReadOnlySpan<BFloat16> source, Span<float> dest)
    {
        var bits = MemoryMarshal.Cast<BFloat16, ushort>(source);
        for (var i = 0; i < bits.Length; i++)
            dest[i] = BitConverter.UInt32BitsToSingle((uint)bits[i] << 16);
    }

    static void PrintComparison(CaseResult @float, CaseResult bf16)
    {
        Console.WriteLine("=== A/B comparison (BFloat16 vs float) ===");
        PrintRatio("Packed embedding memory", bf16.PackedBytes, @float.PackedBytes, smallerIsBetter: true, unit: "bytes");
        PrintRatio("Buffer capacity memory", bf16.BufferBytes, @float.BufferBytes, smallerIsBetter: true, unit: "bytes");
        PrintRatio("Upsert median", bf16.UpsertMedianMs, @float.UpsertMedianMs, smallerIsBetter: true, unit: "ms");
        PrintRatio("Search median (end-to-end)", bf16.SearchMedianMs, @float.SearchMedianMs, smallerIsBetter: true, unit: "ms");
        PrintRatio("Pure scan median (cosine)", bf16.ScanMedianMs, @float.ScanMedianMs, smallerIsBetter: true, unit: "ms");
        PrintRatio("Get/materialize median", bf16.GetMedianMs, @float.GetMedianMs, smallerIsBetter: true, unit: "ms");
        PrintRatio("Upsert alloc/run", bf16.UpsertAllocBytes, @float.UpsertAllocBytes, smallerIsBetter: true, unit: "bytes");
        PrintRatio("Search alloc/run", bf16.SearchAllocBytes, @float.SearchAllocBytes, smallerIsBetter: true, unit: "bytes");
        PrintRatio("Get alloc/run", bf16.GetAllocBytes, @float.GetAllocBytes, smallerIsBetter: true, unit: "bytes");
    }

    static void PrintRatio(string label, double bf16, double @float, bool smallerIsBetter, string unit)
    {
        var ratio = @float == 0 ? double.NaN : bf16 / @float;
        var deltaPct = @float == 0 ? double.NaN : ((bf16 - @float) / @float) * 100.0;
        var verdict = double.IsNaN(ratio) ? "n/a"
            : Math.Abs(deltaPct) < 1.0 ? "≈ same"
            : (deltaPct < 0) == smallerIsBetter ? "better"
            : "worse";
        Console.WriteLine($"  {label,-28} float={FormatValue(@float, unit),-14} bf16={FormatValue(bf16, unit),-14} ratio={ratio:F3}x  delta={deltaPct:+0.0;-0.0;0.0}%  {verdict}");
    }

    static string FormatValue(double value, string unit) => unit switch
    {
        "bytes" => FormatBytes((long)Math.Max(0, value)),
        "ms" => $"{value:F2} ms",
        _ => $"{value:F2} {unit}"
    };

    static void PrintQualityDelta(CaseResult @float, CaseResult bf16, List<QueryCase> queries)
    {
        Console.WriteLine("=== Quality delta (BFloat16 vs float, top-k) ===");
        var allDeltas = new List<double>();
        var overlapSum = 0;
        foreach (var q in queries)
        {
            var f = @float.PerQueryTop[q.Text];
            var b = bf16.PerQueryTop[q.Text];
            var fIds = f.Select(x => x.Id).ToList();
            var bIds = b.Select(x => x.Id).ToList();
            var overlap = fIds.Intersect(bIds, StringComparer.Ordinal).Count();
            overlapSum += overlap;

            // Compare scores by rank position for common ids (by id match).
            var fById = f.ToDictionary(x => x.Id, x => x.Score, StringComparer.Ordinal);
            var bById = b.ToDictionary(x => x.Id, x => x.Score, StringComparer.Ordinal);
            var common = fById.Keys.Intersect(bById.Keys, StringComparer.Ordinal).ToList();
            var deltas = common.Select(id => Math.Abs(fById[id] - bById[id])).ToList();
            allDeltas.AddRange(deltas);
            var maxDelta = deltas.Count > 0 ? deltas.Max() : 0;
            var meanDelta = deltas.Count > 0 ? deltas.Average() : 0;

            Console.WriteLine($"  [{overlap,2}/{Math.Max(fIds.Count, bIds.Count),2} overlap] maxΔ={maxDelta:F6} meanΔ={meanDelta:F6}  query=\"{q.Text}\"");
            if (fIds.Count > 0 && bIds.Count > 0 && (overlap < Math.Min(fIds.Count, bIds.Count)))
            {
                var onlyFloat = fIds.Except(bIds, StringComparer.Ordinal).Take(2);
                var onlyBf16 = bIds.Except(fIds, StringComparer.Ordinal).Take(2);
                foreach (var id in onlyFloat)
                    Console.WriteLine($"      float-only: {id} ({fById[id]:F6})");
                foreach (var id in onlyBf16)
                    Console.WriteLine($"      bf16-only:  {id} ({bById[id]:F6})");
            }
        }

        var avgOverlap = queries.Count == 0 ? 0 : (double)overlapSum / queries.Count;
        Console.WriteLine($"  aggregate: avg overlap {avgOverlap:F2}/{SearchTop}, max abs delta {(allDeltas.Count > 0 ? allDeltas.Max() : 0):F6}, mean abs delta {(allDeltas.Count > 0 ? allDeltas.Average() : 0):F6}");
    }

    static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2.0 : sorted[mid];
    }

    static double Median(List<long> values)
    {
        if (values.Count == 0) return 0;
        var sorted = values.OrderBy(v => v).ToList();
        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 0 ? (sorted[mid - 1] + sorted[mid]) / 2.0 : sorted[mid];
    }

    static void ForceGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB"];
        double value = bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : $"{value:F2} {units[unit]}";
    }

    sealed record ChunkSeed(string Id, string FilePath, string Content, string Language, int LineStart, int LineEnd);
    sealed record EmbeddedChunk(ChunkSeed Seed, ReadOnlyMemory<float> Vector);
    sealed record QueryCase(string Text, ReadOnlyMemory<float> Vector);
    sealed record ScoredHit(string Id, double Score);
    sealed record CaseResult(
        string Label,
        int ElementSize,
        int Dimension,
        int LiveSlots,
        int BufferLength,
        long PackedBytes,
        long BufferBytes,
        double UpsertMedianMs,
        double SearchMedianMs,
        double ScanMedianMs,
        double GetMedianMs,
        long UpsertAllocBytes,
        long SearchAllocBytes,
        long GetAllocBytes,
        Dictionary<string, List<ScoredHit>> PerQueryTop);
}


