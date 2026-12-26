namespace Nomad.Chat;

/// <summary>
/// Hybrid Search (EMBEDDING-01 §7): злиття результатів FTS5 і семантичного пошуку.
/// Механізм ранжування — Reciprocal Rank Fusion (RRF):
/// score = w_fts / (k + rank_fts) + w_sem / (k + rank_sem), де rank — позиція в каналі (з 1).
/// Початкові параметри: k = 60, w_fts = 1.0, w_sem = 1.0; налаштовуються в embedding.rrfK / ftsWeight /
/// semanticWeight і калібруються на реальних запитах (див. docs/REPORT.md, docs/TEST_RESULTS.md).
/// Дублікати усуваються за ключем (джерело + документ/запис + фрагмент); поля джерела й довіри
/// беруться з наявних даних і не змінюються пошуком.
/// </summary>
public static class HybridRanker
{
    public const string SearchTypeFts = "fts";
    public const string SearchTypeSemantic = "semantic";
    public const string SearchTypeHybrid = "hybrid";

    /// <summary>RRF-злиття для бази знань (один канал FTS + один канал semantic).</summary>
    public static List<SearchHit> FuseKnowledge(IReadOnlyList<SearchHit> fts, IReadOnlyList<SearchHit> semantic,
        EmbeddingFusionOptions options, int limit)
    {
        var k = Math.Max(1, options.RrfK);
        var entries = new Dictionary<string, FusedKnowledge>(StringComparer.Ordinal);
        var order = new List<string>();

        void Track(string key, Action<FusedKnowledge> apply)
        {
            if (!entries.TryGetValue(key, out var e))
            {
                e = new FusedKnowledge();
                entries[key] = e;
                order.Add(key);
            }
            apply(e);
        }

        for (var i = 0; i < fts.Count; i++)
        {
            var h = fts[i];
            var key = h.DocumentId + "|" + h.ChunkIndex;
            var rank = i + 1;
            Track(key, e =>
            {
                e.Fts = h;
                e.Score += options.FtsWeight / (k + rank);
                e.FtsScore = h.Score;
            });
        }
        for (var i = 0; i < semantic.Count; i++)
        {
            var h = semantic[i];
            var key = h.DocumentId + "|" + h.ChunkIndex;
            var rank = i + 1;
            Track(key, e =>
            {
                e.Semantic = h;
                e.Score += options.SemanticWeight / (k + rank);
                e.SemanticScore = h.SemanticScore ?? h.Score;
            });
        }

        var result = new List<SearchHit>(entries.Count);
        foreach (var key in order)
        {
            var e = entries[key];
            var ftsHit = e.Fts;
            var semHit = e.Semantic;
            var b = ftsHit ?? semHit!;
            var both = ftsHit is not null && semHit is not null;
            result.Add(new SearchHit
            {
                DocumentId = b.DocumentId,
                ChunkIndex = b.ChunkIndex,
                Heading = b.Heading ?? semHit?.Heading,
                Title = b.Title,
                SourceType = b.SourceType,
                Origin = b.Origin,
                Language = b.Language,
                ImportedAt = b.ImportedAt,
                SourceName = b.SourceName,
                Snippet = !string.IsNullOrWhiteSpace(ftsHit?.Snippet) ? ftsHit!.Snippet : semHit?.Snippet ?? b.Snippet,
                Score = Math.Round(e.Score, 6),
                SemanticScore = e.SemanticScore is double s ? Math.Round(s, 4) : null,
                SearchType = both ? SearchTypeHybrid : ftsHit is not null ? SearchTypeFts : SearchTypeSemantic
            });
        }
        return result
            .OrderByDescending(h => h.Score)
            .ThenByDescending(h => h.SemanticScore ?? double.MinValue)
            .ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => h.ChunkIndex)
            .Take(Math.Max(1, limit))
            .ToList();
    }

    /// <summary>
    /// Злиття одного каналу (FTS_ONLY або SEMANTIC_ONLY): без RRF, оцінка = власна оцінка каналу.
    /// Результати KB і пам'яті впорядковуються за нормалізованою в межах джерела оцінкою
    /// (щоб bm25 бази знань і оцінка пам'яті 0..1 були зіставні), далі за назвою та номером фрагмента.
    /// </summary>
    public static List<EmbeddingSearchHit> MergeSingleChannel(IReadOnlyList<EmbeddingSearchHit> kb,
        IReadOnlyList<EmbeddingSearchHit> memory, bool semantic, int limit)
    {
        var items = new List<(EmbeddingSearchHit Hit, double Normalized)>();
        void Collect(IReadOnlyList<EmbeddingSearchHit> list)
        {
            double max = 0;
            foreach (var h in list) max = Math.Max(max, h.Score);
            foreach (var h in list) items.Add((h, max > 0 ? h.Score / max : 0));
        }
        Collect(kb);
        Collect(memory);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<EmbeddingSearchHit>();
        foreach (var it in items
                     .OrderByDescending(x => x.Normalized)
                     .ThenByDescending(x => x.Hit.Score)
                     .ThenBy(x => x.Hit.Title, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(x => x.Hit.ChunkIndex))
        {
            var h = it.Hit;
            var key = h.SourceKind + "|" + h.SourceId + "|" + h.ChunkIndex;
            if (!seen.Add(key)) continue;
            ordered.Add(new EmbeddingSearchHit
            {
                SourceKind = h.SourceKind,
                SourceId = h.SourceId,
                DocumentId = h.DocumentId,
                MemoryId = h.MemoryId,
                ChunkIndex = h.ChunkIndex,
                Heading = h.Heading,
                Title = h.Title,
                SourceType = h.SourceType,
                Origin = h.Origin,
                Language = h.Language,
                ImportedAt = h.ImportedAt,
                SourceName = h.SourceName,
                Snippet = h.Snippet,
                Score = Math.Round(h.Score, 4),
                FtsScore = semantic ? null : Math.Round(h.FtsScore ?? h.Score, 4),
                SemanticScore = semantic ? Math.Round(h.SemanticScore ?? h.Score, 4) : null,
                SearchType = semantic ? SearchTypeSemantic : SearchTypeFts
            });
            if (ordered.Count >= Math.Max(1, limit)) break;
        }
        return ordered;
    }

    /// <summary>RRF-злиття для уніфікованого пошуку (KB + пам'ять; канали FTS і semantic).</summary>
    public static List<EmbeddingSearchHit> FuseUnified(
        IReadOnlyList<EmbeddingSearchHit> kbFts, IReadOnlyList<EmbeddingSearchHit> memoryFts,
        IReadOnlyList<EmbeddingSearchHit> kbSemantic, IReadOnlyList<EmbeddingSearchHit> memorySemantic,
        EmbeddingFusionOptions options, int limit)
    {
        var k = Math.Max(1, options.RrfK);
        var entries = new Dictionary<string, FusedUnified>(StringComparer.Ordinal);
        var order = new List<string>();

        void Track(EmbeddingSearchHit h, double weight, bool fts, int rank)
        {
            var key = h.SourceKind + "|" + h.SourceId + "|" + h.ChunkIndex;
            if (!entries.TryGetValue(key, out var e))
            {
                e = new FusedUnified();
                entries[key] = e;
                order.Add(key);
            }
            var delta = weight / (k + rank);
            e.Score += delta;
            if (fts)
            {
                e.Fts = h;
                e.HasFts = true;
                e.FtsScore = h.FtsScore ?? h.Score;
            }
            else
            {
                e.Semantic = h;
                e.HasSemantic = true;
                e.SemanticScore = h.SemanticScore ?? h.Score;
            }
        }

        for (var i = 0; i < kbFts.Count; i++) Track(kbFts[i], options.FtsWeight, true, i + 1);
        for (var i = 0; i < memoryFts.Count; i++) Track(memoryFts[i], options.FtsWeight, true, i + 1);
        for (var i = 0; i < kbSemantic.Count; i++) Track(kbSemantic[i], options.SemanticWeight, false, i + 1);
        for (var i = 0; i < memorySemantic.Count; i++) Track(memorySemantic[i], options.SemanticWeight, false, i + 1);

        var result = new List<EmbeddingSearchHit>(entries.Count);
        foreach (var key in order)
        {
            var e = entries[key];
            var b = e.Fts ?? e.Semantic!;
            var s = e.Semantic;
            result.Add(new EmbeddingSearchHit
            {
                SourceKind = b.SourceKind,
                SourceId = b.SourceId,
                DocumentId = b.DocumentId,
                MemoryId = b.MemoryId,
                ChunkIndex = b.ChunkIndex,
                Heading = b.Heading ?? s?.Heading,
                Title = b.Title,
                SourceType = b.SourceType,
                Origin = b.Origin,
                Language = b.Language,
                ImportedAt = b.ImportedAt,
                SourceName = b.SourceName,
                Snippet = !string.IsNullOrWhiteSpace(e.Fts?.Snippet) ? e.Fts!.Snippet : s?.Snippet ?? b.Snippet,
                Score = Math.Round(e.Score, 6),
                FtsScore = e.HasFts ? Math.Round(e.FtsScore, 4) : null,
                SemanticScore = e.HasSemantic ? Math.Round(e.SemanticScore, 4) : null,
                SearchType = e.HasFts && e.HasSemantic ? SearchTypeHybrid : e.HasFts ? SearchTypeFts : SearchTypeSemantic
            });
        }
        return result
            .OrderByDescending(h => h.Score)
            .ThenByDescending(h => h.SemanticScore ?? double.MinValue)
            .ThenBy(h => h.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(h => h.ChunkIndex)
            .Take(Math.Max(1, limit))
            .ToList();
    }

    private sealed class FusedKnowledge
    {
        public SearchHit? Fts;
        public SearchHit? Semantic;
        public double Score;
        public double FtsScore;
        public double? SemanticScore;
    }

    private sealed class FusedUnified
    {
        public EmbeddingSearchHit? Fts;
        public EmbeddingSearchHit? Semantic;
        public bool HasFts;
        public bool HasSemantic;
        public double Score;
        public double FtsScore;
        public double SemanticScore;
    }
}
