using System.Diagnostics;
using System.Globalization;
using Nomad.Ai;
using Nomad.Core.Logging;
using Nomad.Core.Resources;
using Nomad.Core.Storage;

namespace Nomad.Chat.Resources;

/// <summary>Режими адаптивного керування ресурсами (RESOURCE-01 §3).</summary>
public static class AdaptiveModes
{
    /// <summary>Достатньо ресурсів: LLM і embedding-модель можуть працювати одночасно та залишатися в пам'яті.</summary>
    public const string Parallel = "PARALLEL";
    /// <summary>Обмежені ресурси: моделі працюють по черзі (пошук → звільнення embedding → повторна перевірка RAM → LLM).</summary>
    public const string Sequential = "SEQUENTIAL";
    /// <summary>Критично мало ресурсів: контрольована відмова з поясненням.</summary>
    public const string Refused = "REFUSED";
    /// <summary>Ресурсне рішення не потрібне (LLM не задіяна або потребу неможливо оцінити).</summary>
    public const string Direct = "DIRECT";
}

public sealed record AdaptiveDecision(
    string Mode,
    string ReasonCode,
    string Explanation,
    double TotalRamGb,
    double AvailableRamGb,
    double ReserveMb,
    double EmbeddingMb,
    double LlmMb,
    bool EmbeddingActive,
    bool LlmActive,
    bool Simulated,
    double ProjectedFreeMb);

public sealed record AdaptiveLlmPreparation(bool Allowed, string Mode, string ReasonCode, string? Explanation)
{
    public static AdaptiveLlmPreparation Proceed(string mode, string reason) => new(true, mode, reason, null);
    public static AdaptiveLlmPreparation Refuse(string reason, string explanation) => new(false, AdaptiveModes.Refused, reason, explanation);
}

/// <summary>
/// RESOURCE-01 — адаптивне керування ресурсами робочого NOMAD без прив'язки до конкретного обладнання.
/// Рішення ухвалюються за фактичними доступними ресурсами (ResourcePolicy.Snapshot: реальна RAM ОС
/// або контрольована імітація для тестів), а не за назвою процесора чи загальним обсягом RAM.
/// Режими: PARALLEL (обидві моделі вміщуються), SEQUENTIAL (пошук → коректне завершення embedding-процесу →
/// повторна перевірка RAM → запуск LLM з уже зібраними результатами пошуку), REFUSED (контрольована відмова з поясненням).
/// Усі події пишуться в наявний журнал: текстовий (INomadLog, джерело "resources") і system_events (NomadDatabase).
/// </summary>
public sealed class AdaptiveResourceManager
{
    private const int RecheckTimeoutMs = 4000;
    private const int RecheckIntervalMs = 100;

    private readonly ResourcePolicy _resources;
    private readonly INomadLog _log;
    private readonly NomadDatabase? _db;
    private readonly IAdaptiveLlmControl? _llm;
    private readonly IAdaptiveEmbeddingControl? _embedding;

    public AdaptiveResourceManager(ResourcePolicy resources, INomadLog log, NomadDatabase? db = null,
        IAdaptiveLlmControl? llm = null, IAdaptiveEmbeddingControl? embedding = null)
    {
        _resources = resources;
        _log = log;
        _db = db;
        _llm = llm;
        _embedding = embedding;
    }

    // ==================== рішення (чиста логіка, тестується окремо) ====================

    /// <summary>Рішення перед запуском LLM (фаза 2 запиту).</summary>
    public static AdaptiveDecision DecideForLlm(ResourceSnapshot snapshot, int embeddingMb, bool embeddingActive,
        bool embeddingPlanned, int llmMb, bool llmActive)
    {
        var m = Numbers(snapshot);
        if (llmActive)
            return Build(AdaptiveModes.Parallel, "llm_already_loaded",
                $"Режим PARALLEL: LLM уже завантажена в пам'яті — повторне використання без перезапуску " +
                $"(вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, резерв {snapshot.RamReservePercent}% = {m.ReserveMb:0} МБ).",
                m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, m.AvailMb - llmMb);

        if (embeddingActive)
        {
            // Активна embedding-модель уже врахована в доступній RAM (ОС або footprint імітації).
            var after = m.AvailMb - llmMb;
            if (m.Fits(after, llmMb))
                return Build(AdaptiveModes.Parallel, "fits_with_active_embedding",
                    $"Режим PARALLEL: embedding-модель активна, але ресурсів достатньо для одночасної роботи LLM " +
                    $"(вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ; LLM ~{llmMb} МБ + резерв {m.ReserveMb:0} МБ; залишиться ~{after:0} МБ). " +
                    "Обидві моделі залишаються в пам'яті.",
                    m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, after);
            return Build(AdaptiveModes.Sequential, "release_embedding_for_llm",
                $"Режим SEQUENTIAL: одночасно LLM і embedding-модель не вміщуються " +
                $"(вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ; LLM ~{llmMb} МБ + резерв {m.ReserveMb:0} МБ; після LLM залишилося б ~{after:0} МБ). " +
                "Embedding-процес буде коректно завершено, RAM перевірено повторно, LLM запущено; результати пошуку збережено.",
                m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, after);
        }

        if (!embeddingPlanned || embeddingMb <= 0)
        {
            var after = m.AvailMb - llmMb;
            if (m.Fits(after, llmMb))
                return Build(AdaptiveModes.Parallel, "llm_fits_alone",
                    $"Режим PARALLEL: embedding-модель не задіяна; вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, " +
                    $"LLM ~{llmMb} МБ + резерв {m.ReserveMb:0} МБ; залишиться ~{after:0} МБ.",
                    m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, after);
            if (m.FitsWithoutReserve(after))
                return Build(AdaptiveModes.Parallel, "llm_fits_alone",
                    $"Режим PARALLEL: embedding-модель не задіяна; вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, LLM ~{llmMb} МБ; " +
                    $"після запуску залишиться ~{after:0} МБ — менше адаптивного запасу {m.ReserveMb:0} МБ. " +
                    "Це попередження, не заборона: запуск дозволено; якщо RAM не вистачить, буде повідомлено про фактичну помилку завантаження.",
                    m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, after);
            return Build(AdaptiveModes.Refused, "llm_insufficient_ram",
                $"Режим REFUSED: недостатньо RAM — навіть одна LLM (~{llmMb} МБ) не вміщується без резерву " +
                $"(вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, після запуску бракує ~{Math.Max(0, -after):0} МБ; адаптивний запас {m.ReserveMb:0} МБ — лише попередження).",
                m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, after);
        }

        // Жодна модель не активна: перевіряємо, чи вміщуються обидві разом.
        var bothAfter = m.AvailMb - embeddingMb - llmMb;
        if (m.Fits(bothAfter, embeddingMb + llmMb))
            return Build(AdaptiveModes.Parallel, "both_fit",
                $"Режим PARALLEL: достатньо ресурсів для одночасної роботи LLM і embedding-моделі " +
                $"(вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ; LLM ~{llmMb} МБ + embedding ~{embeddingMb} МБ + резерв {m.ReserveMb:0} МБ; " +
                $"залишиться ~{bothAfter:0} МБ). Моделі залишаються в пам'яті та повторно використовуються.",
                m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, bothAfter);
        var llmAfter = m.AvailMb - llmMb;
        if (m.FitsWithoutReserve(llmAfter))
            return Build(AdaptiveModes.Sequential, "sequential_embedding_then_llm",
                $"Режим SEQUENTIAL: разом обидві моделі не вміщуються із адаптивним запасом {m.ReserveMb:0} МБ " +
                $"(потрібно ~{embeddingMb + llmMb} МБ, вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ), але LLM окремо вміщується за оцінкою " +
                $"(~{llmMb} МБ, залишиться ~{llmAfter:0} МБ" +
                (m.Fits(llmAfter, llmMb) ? "). " : "; це попередження, не заборона — запуск дозволено). ") +
                "Порядок: пошук → коректне завершення embedding-процесу → повторна перевірка RAM → запуск LLM.",
                m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, bothAfter);
        return Build(AdaptiveModes.Refused, "llm_insufficient_ram",
            $"Режим REFUSED: недостатньо RAM — навіть одна LLM (~{llmMb} МБ) не вміщується без резерву " +
            $"(вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, після запуску бракує ~{Math.Max(0, -llmAfter):0} МБ; адаптивний запас {m.ReserveMb:0} МБ — лише попередження).",
            m, embeddingMb, llmMb, embeddingActive, llmActive, snapshot, bothAfter);
    }

    /// <summary>Рішення перед семантичним пошуком (фаза 1 запиту): чи звільняти LLM, щоб embedding-модель умістилася.</summary>
    public static AdaptiveDecision DecideForEmbedding(ResourceSnapshot snapshot, int embeddingMb, bool embeddingActive,
        bool embeddingPlanned, int llmMb, bool llmActive)
    {
        var m = Numbers(snapshot);
        if (embeddingActive)
            return Build(AdaptiveModes.Parallel, "embedding_already_loaded",
                $"Embedding-модель уже активна (вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ).",
                m, embeddingMb, llmMb, true, llmActive, snapshot, m.AvailMb);
        if (!embeddingPlanned || embeddingMb <= 0)
            return Build(AdaptiveModes.Direct, "embedding_not_planned",
                "Embedding-модель не задіяна або не налаштована; ресурсне рішення для пошуку не потрібне.",
                m, embeddingMb, llmMb, false, llmActive, snapshot, m.AvailMb);

        var after = m.AvailMb - embeddingMb;
        if (!llmActive)
        {
            if (m.Fits(after, embeddingMb))
                return Build(AdaptiveModes.Parallel, "embedding_fits",
                    $"Embedding-модель (~{embeddingMb} МБ) вміщується: вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, резерв {m.ReserveMb:0} МБ.",
                    m, embeddingMb, llmMb, false, false, snapshot, after);
            if (m.FitsWithoutReserve(after))
                return Build(AdaptiveModes.Parallel, "embedding_fits",
                    $"Embedding-модель (~{embeddingMb} МБ) вміщується за оцінкою: вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ; " +
                    $"після запуску залишиться ~{after:0} МБ — менше адаптивного запасу {m.ReserveMb:0} МБ (попередження, не заборона; запуск дозволено).",
                    m, embeddingMb, llmMb, false, false, snapshot, after);
            return Build(AdaptiveModes.Refused, "embedding_insufficient_ram",
                $"Недостатньо RAM для embedding-моделі (~{embeddingMb} МБ): вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ — бракує ~{Math.Max(0, -after):0} МБ навіть без резерву (адаптивний запас {m.ReserveMb:0} МБ — лише попередження); пошук FTS5 працює.",
                m, embeddingMb, llmMb, false, false, snapshot, after);
        }

        // LLM активна: чи вміщується embedding поруч (LLM уже врахована в доступній RAM)?
        if (m.Fits(after, embeddingMb))
            return Build(AdaptiveModes.Parallel, "embedding_fits_with_llm",
                $"Режим PARALLEL: embedding-модель (~{embeddingMb} МБ) вміщується поруч із активною LLM " +
                $"(вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, резерв {m.ReserveMb:0} МБ); LLM залишається в пам'яті.",
                m, embeddingMb, llmMb, false, true, snapshot, after);
        return Build(AdaptiveModes.Sequential, "release_llm_for_embedding",
            $"Режим SEQUENTIAL: embedding-модель (~{embeddingMb} МБ) не вміщується поруч із завантаженою LLM " +
            $"(вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, резерв {m.ReserveMb:0} МБ). LLM буде коректно завершено для пошуку " +
            "та запущено повторно після звільнення embedding-моделі.",
            m, embeddingMb, llmMb, false, true, snapshot, after);
    }

    private readonly record struct RamNumbers(double TotalMb, double AvailMb, double ReserveMb)
    {
        /// <summary>Запас RAM для вибору послідовного режиму/попередження (не є забороною запуску).</summary>
        public bool Fits(double afterMb, double needMb) => TotalMb <= 0 || afterMb >= ReserveMb;
        /// <summary>Модель уміщується у фактично вільну RAM за оцінкою — запуск дозволено навіть нижче адаптивного запасу.</summary>
        public bool FitsWithoutReserve(double afterMb) => TotalMb <= 0 || afterMb >= 0;
    }

    private static RamNumbers Numbers(ResourceSnapshot snapshot)
    {
        var totalMb = snapshot.TotalRamGb * 1024d;
        var availMb = snapshot.AvailableRamGb * 1024d;
        // Адаптивна політика: явний резерв власника (1–60%) або мінімальний безпечний залишок 3% фізичної RAM.
        var reserveMb = totalMb * ResourcePolicy.EffectiveRamReservePercent(snapshot.RamReservePercent) / 100d;
        return new RamNumbers(totalMb, availMb, reserveMb);
    }

    private static AdaptiveDecision Build(string mode, string reason, string explanation, RamNumbers m, int embeddingMb,
        int llmMb, bool embeddingActive, bool llmActive, ResourceSnapshot snapshot, double projectedFreeMb) =>
        new(mode, reason, explanation, snapshot.TotalRamGb, snapshot.AvailableRamGb, Math.Round(m.ReserveMb),
            embeddingMb, llmMb, embeddingActive, llmActive, snapshot.RamSimulated, Math.Round(projectedFreeMb));

    // ==================== фаза 1: підготовка до семантичного пошуку ====================

    /// <summary>
    /// Викликається перед семантичним пошуком. У послідовному режимі, якщо LLM займає RAM і embedding-модель
    /// поруч не вміщується, коректно завершує LLM-процес, щоб гібридний пошук працював і на машинах з обмеженою RAM.
    /// Повертає рішення (для журналу/діагностики). Ніколи не кидає винятків.
    /// </summary>
    public AdaptiveDecision PrepareForEmbedding(string? requestId = null)
    {
        try
        {
            var snap = SafeSnapshot();
            var embPlan = SafeEmbeddingPlan();
            var llmPlan = SafeLlmPlan();
            var embPlanned = embPlan is { Available: true };
            var embMb = embPlanned ? embPlan!.EstimateMb : 0;
            var embActive = embPlanned && embPlan!.Running;
            var llmAvailable = llmPlan is { Available: true };
            var llmMb = llmAvailable ? llmPlan!.EstimateMb : 0;
            var llmActive = llmAvailable && llmPlan!.Running;

            var decision = DecideForEmbedding(snap, embMb, embActive, embPlanned, llmMb, llmActive);
            if (decision.Mode == AdaptiveModes.Sequential)
            {
                LogDecision(requestId, decision, "release_llm_for_embedding");
                var released = SafeReleaseLlm("послідовний режим: звільнення RAM для embedding-пошуку");
                if (released)
                {
                    var recheck = RecheckForEmbedding(embMb);
                    LogEvent(requestId, "resources", "adaptive",
                        $"Звільнення ресурсів: LLM-процес завершено для embedding-пошуку; повторна перевірка RAM: {recheck.Message}",
                        Meta(requestId, decision.Mode, decision.ReasonCode, snap, embMb, llmMb, false, false, recheck.Fits ? "release_llm_recheck_ok" : "release_llm_recheck_low"));
                }
                else
                {
                    LogEvent(requestId, "resources", "adaptive",
                        "LLM-процес не вдалося звільнити автоматично (можливо, активна генерація); embedding-пошук спробує запуститися за наявними ресурсами.",
                        Meta(requestId, decision.Mode, decision.ReasonCode, snap, embMb, llmMb, false, true, "release_llm_not_released"));
                }
            }
            else if (decision.Mode == AdaptiveModes.Refused)
            {
                LogEvent(requestId, "resources", "adaptive", decision.Explanation,
                    Meta(requestId, decision.Mode, decision.ReasonCode, snap, embMb, llmMb, false, llmActive, "embedding_insufficient_ram"));
            }
            return decision;
        }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Помилка підготовки ресурсів для embedding-пошуку: {ex.Message}"); } catch { /* ignore */ }
            return new AdaptiveDecision(AdaptiveModes.Direct, "error", ex.Message, 0, 0, 0, 0, 0, false, false, false, 0);
        }
    }

    private (bool Fits, string Message) RecheckForEmbedding(int embeddingMb)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var snap = SafeSnapshot();
            var m = Numbers(snap);
            var after = m.AvailMb - embeddingMb;
            var fits = m.FitsWithoutReserve(after);
            if (fits || sw.ElapsedMilliseconds >= RecheckTimeoutMs)
                return (fits, $"вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, потрібно для embedding ~{embeddingMb} МБ (адаптивний запас {m.ReserveMb:0} МБ — попередження); " +
                              $"{(fits ? "достатньо" : "недостатньо")} (за {sw.ElapsedMilliseconds} мс)");
            Thread.Sleep(RecheckIntervalMs);
        }
    }

    // ==================== фаза 2: підготовка до запуску LLM ====================

    /// <summary>
    /// Викликається перед запуском локальної LLM. Повертає дозвіл (PARALLEL/SEQUENTIAL) або контрольовану відмову
    /// з поясненням (REFUSED). У послідовному режимі коректно завершує embedding-процес, повторно перевіряє RAM
    /// після завершення процесу і лише тоді дозволяє запуск LLM; результати пошуку в Unified Context зберігаються.
    /// Ніколи не кидає винятків (крім скасування запиту користувачем).
    /// </summary>
    public async Task<AdaptiveLlmPreparation> PrepareForLlmAsync(string? requestId, CancellationToken cancellationToken = default)
    {
        try
        {
            var llmPlan = SafeLlmPlan();
            if (_llm is null || llmPlan is null || !llmPlan.Available)
                return AdaptiveLlmPreparation.Proceed(AdaptiveModes.Direct, "llm_not_planned");

            var embPlan = SafeEmbeddingPlan();
            var embPlanned = embPlan is { Available: true };
            var embMb = embPlanned ? embPlan!.EstimateMb : 0;
            var embActive = embPlanned && embPlan!.Running;
            var llmMb = llmPlan.EstimateMb;

            var snap = SafeSnapshot();
            var decision = DecideForLlm(snap, embMb, embActive, embPlanned, llmMb, llmPlan.Running);
            LogDecision(requestId, decision, "llm_prepare");

            if (decision.Mode == AdaptiveModes.Parallel)
                return AdaptiveLlmPreparation.Proceed(AdaptiveModes.Parallel, decision.ReasonCode);

            if (decision.Mode == AdaptiveModes.Refused)
            {
                var explanation = RefusalExplanation(snap, llmMb, false);
                SafeRecordRefusal(explanation);
                LogEvent(requestId, "resources", "adaptive", "Відмова: " + explanation,
                    Meta(requestId, AdaptiveModes.Refused, decision.ReasonCode, snap, embMb, llmMb, embActive, llmPlan.Running, "refusal"));
                return AdaptiveLlmPreparation.Refuse(decision.ReasonCode, explanation);
            }

            // SEQUENTIAL: коректно завершити embedding-процес (якщо активний), звільнити ресурси.
            if (embActive)
            {
                var released = SafeReleaseEmbedding("послідовний режим: звільнення RAM для запуску LLM");
                LogEvent(requestId, "resources", "adaptive",
                    released
                        ? $"Звільнення ресурсів: embedding-модель коректно завершено (звільнено ~{embMb} МБ); результати пошуку збережено."
                        : "Звільнення ресурсів: embedding-процес не завершено автоматично (активний запит або помилка зупинки).",
                    Meta(requestId, AdaptiveModes.Sequential, decision.ReasonCode, snap, embMb, llmMb, embActive, llmPlan.Running, released ? "release_embedding" : "release_embedding_failed"));
            }

            // Повторна перевірка RAM після завершення процесу.
            var (fits, recheckSnap, message) = await RecheckAfterReleaseAsync(llmPlan, cancellationToken);
            LogEvent(requestId, "resources", "adaptive", "Повторна перевірка RAM: " + message,
                Meta(requestId, AdaptiveModes.Sequential, decision.ReasonCode, recheckSnap, embMb, llmMb, false, llmPlan.Running, fits ? "recheck_ok" : "recheck_low"));

            if (fits)
                return AdaptiveLlmPreparation.Proceed(AdaptiveModes.Sequential, decision.ReasonCode);

            var refused = RefusalExplanation(recheckSnap, llmMb, true);
            SafeRecordRefusal(refused);
            LogEvent(requestId, "resources", "adaptive", "Відмова після звільнення ресурсів: " + refused,
                Meta(requestId, AdaptiveModes.Refused, "llm_insufficient_ram_after_release", recheckSnap, embMb, llmMb, false, llmPlan.Running, "refusal_after_release"));
            return AdaptiveLlmPreparation.Refuse("llm_insufficient_ram_after_release", refused);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Помилка адаптивної підготовки LLM: {ex.Message}; запуск за наявними правилами провайдера."); } catch { /* ignore */ }
            return AdaptiveLlmPreparation.Proceed(AdaptiveModes.Direct, "adaptive_error");
        }
    }

    private async Task<(bool Fits, ResourceSnapshot Snapshot, string Message)> RecheckAfterReleaseAsync(ModelMemoryPlan llmPlan, CancellationToken cancellationToken)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var snap = SafeSnapshot();
            var m = Numbers(snap);
            var after = m.AvailMb - llmPlan.EstimateMb;
            var fits = m.FitsWithoutReserve(after);
            var embRunning = SafeEmbeddingPlan() is { Running: true };
            if (fits || sw.ElapsedMilliseconds >= RecheckTimeoutMs)
            {
                var reserveText = after >= m.ReserveMb
                    ? $"адаптивний запас {m.ReserveMb:0} МБ збережено"
                    : $"попередження: залишок ~{after:0} МБ менший за адаптивний запас {m.ReserveMb:0} МБ (запуск дозволено)";
                var msg = $"вільно {m.AvailMb:0} МБ із {m.TotalMb:0} МБ, потрібно для LLM ~{llmPlan.EstimateMb} МБ " +
                          $"(після запуску залишилося б ~{after:0} МБ; {reserveText}); embedding-процес активний: {(embRunning ? "так" : "ні")}; " +
                          $"{(fits ? "ресурсів достатньо" : "ресурсів недостатньо")} (перевірка за {sw.ElapsedMilliseconds} мс).";
                return (fits, snap, msg);
            }
            await Task.Delay(RecheckIntervalMs, cancellationToken);
        }
    }

    // ==================== завершення після контрольної відмови ====================

    /// <summary>
    /// RESOURCE-01: після контрольованої відмови базовий механізм формує відповідь і може знову залучити
    /// embedding-модель для пошуку. Щоб при критично малих ресурсах не залишати модель зайнятою,
    /// після формування відповіді embedding-процес коректно завершується, а подія потрапляє в журнал.
    /// Ніколи не кидає винятків.
    /// </summary>
    public void ReleaseEmbeddingAfterRefusal(string? requestId, string? refusalReason = null)
    {
        try
        {
            var plan = SafeEmbeddingPlan();
            if (plan is not { Running: true }) return;
            var released = SafeReleaseEmbedding("контрольована відмова: звільнення embedding-моделі після формування базової відповіді");
            var snap = SafeSnapshot();
            var llmPlan = SafeLlmPlan();
            var llmMb = llmPlan is { Available: true } ? llmPlan.EstimateMb : 0;
            LogEvent(requestId, "resources", "adaptive",
                released
                    ? $"Звільнення ресурсів: embedding-модель коректно завершено після контрольованої відмови (звільнено ~{plan.EstimateMb} МБ); результати пошуку збережено."
                    : "Звільнення ресурсів: embedding-модель не вдалося завершити після контрольованої відмови (можливо, активний фоновий запит).",
                Meta(requestId, AdaptiveModes.Refused, refusalReason ?? "refusal", snap, plan.EstimateMb, llmMb, false, false,
                    released ? "release_after_refusal" : "release_after_refusal_failed"));
        }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Помилка звільнення embedding-моделі після відмови: {ex.Message}"); } catch { /* ignore */ }
        }
    }

    // ==================== журналювання ====================

    /// <summary>Фіксує результат виконання запиту в наявному журналі (текст + system_events).</summary>
    public void RecordRequestResult(string? requestId, string route, string adaptiveMode, bool llmUsed, string? warning, string? llmNotice = null)
    {
        try
        {
            var message = $"Результат запиту {requestId ?? "н/д"}: route={route}, adaptiveMode={adaptiveMode}, llm={(llmUsed ? "yes" : "no")}" +
                          (string.IsNullOrWhiteSpace(warning) ? "" : $", warning={warning}") +
                          (string.IsNullOrWhiteSpace(llmNotice) ? "" : ", llmNotice=так") + ".";
            try { _log.Info("request", message); } catch { /* ignore */ }
            _db?.RecordSystemEvent("request", "adaptive", message, new Dictionary<string, string>
            {
                ["requestId"] = requestId ?? "",
                ["route"] = route,
                ["adaptiveMode"] = adaptiveMode,
                ["llmUsed"] = llmUsed ? "yes" : "no",
                ["warning"] = warning ?? "",
                ["llmNotice"] = string.IsNullOrWhiteSpace(llmNotice) ? "no" : "yes"
            });
        }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Не вдалося записати результат запиту в журнал подій: {ex.Message}"); } catch { /* ignore */ }
        }
    }

    private void LogDecision(string? requestId, AdaptiveDecision d, string phase)
    {
        var prefix = d.Simulated ? "[імітація ресурсів] " : "";
        LogEvent(requestId, "resources", "adaptive", $"{prefix}{d.Explanation}",
            Meta(requestId, d.Mode, d.ReasonCode, d, phase));
    }

    private void LogEvent(string? requestId, string kind, string source, string message, IDictionary<string, string> meta)
    {
        try { _log.Info("resources", message); } catch { /* журнал не має ламати відповідь */ }
        try { _db?.RecordSystemEvent(kind, source, message, meta); } catch { /* ignore */ }
    }

    private static Dictionary<string, string> Meta(string? requestId, string mode, string reason, AdaptiveDecision d, string phase) =>
        new()
        {
            ["requestId"] = requestId ?? "",
            ["phase"] = phase,
            ["mode"] = mode,
            ["reason"] = reason,
            ["totalRamGb"] = d.TotalRamGb.ToString("0.##", CultureInfo.InvariantCulture),
            ["availableRamGb"] = d.AvailableRamGb.ToString("0.##", CultureInfo.InvariantCulture),
            ["reserveMb"] = d.ReserveMb.ToString("0", CultureInfo.InvariantCulture),
            ["embeddingMb"] = d.EmbeddingMb.ToString(CultureInfo.InvariantCulture),
            ["llmMb"] = d.LlmMb.ToString(CultureInfo.InvariantCulture),
            ["embeddingActive"] = d.EmbeddingActive ? "yes" : "no",
            ["llmActive"] = d.LlmActive ? "yes" : "no",
            ["projectedFreeMb"] = d.ProjectedFreeMb.ToString("0", CultureInfo.InvariantCulture),
            ["simulated"] = d.Simulated ? "yes" : "no"
        };

    private static Dictionary<string, string> Meta(string? requestId, string mode, string reason, ResourceSnapshot snap,
        int embeddingMb, int llmMb, bool embeddingActive, bool llmActive, string phase) =>
        new()
        {
            ["requestId"] = requestId ?? "",
            ["phase"] = phase,
            ["mode"] = mode,
            ["reason"] = reason,
            ["totalRamGb"] = snap.TotalRamGb.ToString("0.##", CultureInfo.InvariantCulture),
            ["availableRamGb"] = snap.AvailableRamGb.ToString("0.##", CultureInfo.InvariantCulture),
            ["reserveMb"] = (snap.TotalRamGb * 1024d * ResourcePolicy.EffectiveRamReservePercent(snap.RamReservePercent) / 100d).ToString("0", CultureInfo.InvariantCulture),
            ["embeddingMb"] = embeddingMb.ToString(CultureInfo.InvariantCulture),
            ["llmMb"] = llmMb.ToString(CultureInfo.InvariantCulture),
            ["embeddingActive"] = embeddingActive ? "yes" : "no",
            ["llmActive"] = llmActive ? "yes" : "no",
            ["simulated"] = snap.RamSimulated ? "yes" : "no"
        };

    // ==================== допоміжне ====================

    private ResourceSnapshot SafeSnapshot()
    {
        try { return _resources.Snapshot(); }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Не вдалося отримати знімок ресурсів: {ex.Message}"); } catch { /* ignore */ }
            return new ResourceSnapshot();
        }
    }

    private ModelMemoryPlan? SafeLlmPlan()
    {
        if (_llm is null) return null;
        try { return _llm.GetMemoryPlan(); }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Не вдалося оцінити пам'ять LLM: {ex.Message}"); } catch { /* ignore */ }
            return null;
        }
    }

    private ModelMemoryPlan? SafeEmbeddingPlan()
    {
        if (_embedding is null) return null;
        try { return _embedding.GetMemoryPlan(); }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Не вдалося оцінити пам'ять embedding-моделі: {ex.Message}"); } catch { /* ignore */ }
            return null;
        }
    }

    private bool SafeReleaseLlm(string reason)
    {
        if (_llm is null) return false;
        try { return _llm.ReleaseForResources(reason); }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Помилка звільнення LLM: {ex.Message}"); } catch { /* ignore */ }
            return false;
        }
    }

    private bool SafeReleaseEmbedding(string reason)
    {
        if (_embedding is null) return false;
        try { return _embedding.ReleaseForResources(reason); }
        catch (Exception ex)
        {
            try { _log.Warn("resources", $"Помилка звільнення embedding-моделі: {ex.Message}"); } catch { /* ignore */ }
            return false;
        }
    }

    private void SafeRecordRefusal(string explanation)
    {
        try { _llm?.RecordResourceRefusal(explanation); } catch { /* ignore */ }
    }

    /// <summary>Пояснення контрольованої відмови для користувача (українською, з фактичними числами RAM).</summary>
    public static string RefusalExplanation(ResourceSnapshot snapshot, int llmMb, bool afterRelease)
    {
        var totalMb = snapshot.TotalRamGb * 1024d;
        var availMb = snapshot.AvailableRamGb * 1024d;
        var effectivePercent = ResourcePolicy.EffectiveRamReservePercent(snapshot.RamReservePercent);
        var reserveMb = totalMb * effectivePercent / 100d;
        var after = availMb - llmMb;
        var tail = afterRelease
            ? " навіть після звільнення embedding-моделі"
            : "";
        return $"Контрольована відмова: недостатньо вільної RAM для запуску локальної LLM{tail} " +
               $"(оцінка моделі ~{llmMb} МБ, вільно {availMb:0} МБ із {totalMb:0} МБ, зайнято {Math.Max(0, totalMb - availMb):0} МБ; " +
               $"бракує ~{Math.Max(0, -after):0} МБ навіть без резерву; адаптивний запас {effectivePercent}% = {reserveMb:0} МБ — лише попередження). " +
               "Відповідь сформовано базовим механізмом; результати пошуку збережено. " +
               "Альтернативи: закрити зайві програми, вибрати меншу модель (/ai) або вимкнути embedding-пошук.";
    }
}
