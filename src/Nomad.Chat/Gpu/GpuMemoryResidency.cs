using System.Globalization;
using Nomad.Ai;

namespace Nomad.Chat.Gpu;

/// <summary>Wave 1: бюджет одного пристрою для GpuMemoryResidency (підтверджений VRAM або вільна RAM).</summary>
public sealed record GpuResidencyDeviceBudget
{
    public string Name { get; init; } = "";
    public ulong? TotalBytes { get; init; }
    public ulong ReserveBytes { get; init; }
    public string Source { get; init; } = "";
    public bool IsGpu { get; init; }
}

/// <summary>Wave 1: оточення бюджету пам'яті (пристрої + фактична RAM) для GpuMemoryResidency.</summary>
public sealed record GpuResidencyEnvironment
{
    public IReadOnlyList<GpuResidencyDeviceBudget> Devices { get; init; } = Array.Empty<GpuResidencyDeviceBudget>();
    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }
    public double ModelsFootprintGb { get; init; }
    public string EvaluatedAt { get; init; } = "";
}

/// <summary>
/// Wave 1: GpuMemoryResidency — облік резидентної пам'яті моделей (LLM, Embeddings) за ПОВНИМ слідом
/// (weights + runtime/batch/KV overhead), а не за розміром файлу на диску.
///
/// Гарантія безпечного вивантаження (критерій якості Wave 1): ресурси моделі НІКОЛИ не звільняються,
/// поки модель виконує операцію або має активні запити (ActiveRequests/ActiveOperations &gt; 0). Спроба
/// вивантаження зайнятої моделі повертає DEFERRED з кодом MODEL_BUSY_ACTIVE_REQUESTS; модель залишається
/// резидентною. При тиску пам'яті вивантажуються лише простоюючі моделі (LRU); зайняті не чіпаються.
/// </summary>
public sealed class GpuMemoryResidency
{
    private readonly object _lock = new();
    private readonly object _admitLock = new();
    private readonly Func<GpuResidencyEnvironment> _environment;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Dictionary<string, ResidentEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Func<string, string, bool>> _unloadHandlers = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _events = new();
    private ulong _peakResidentBytes;
    private double _peakRamMb;
    private double _peakVramMb;
    private int _unloadDeferredBusyCount;
    private int _unloadCompletedCount;

    public GpuMemoryResidency(Func<GpuResidencyEnvironment> environment, Func<DateTimeOffset>? clock = null)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _clock = clock ?? (() => DateTimeOffset.Now);
    }

    private sealed class ResidentEntry
    {
        public string Key = "";
        public GpuResidencyRequest Request = new();
        public string State = GpuResidencyStates.Resident;
        public int ActiveRequests;
        public int ActiveOperations;
        public DateTimeOffset LoadedAt;
        public DateTimeOffset LastUsedAt;
        public string ReasonCode = GpuWave1Codes.ResidencyAdmitted;
        public string LastUnloadResult = "";
        public bool Busy => ActiveRequests > 0 || ActiveOperations > 0;
    }

    /// <summary>Реєструє обробник фактичного вивантаження runtime для типу задачі (LLM / EMBEDDINGS).</summary>
    public void RegisterUnloadHandler(string taskType, Func<string, string, bool> handler)
    {
        lock (_lock) _unloadHandlers[taskType] = handler;
    }

    public static string BuildKey(GpuResidencyRequest request)
    {
        var task = string.IsNullOrWhiteSpace(request.TaskType) ? GpuResidencyTaskTypes.Llm : request.TaskType.Trim().ToUpperInvariant();
        var id = !string.IsNullOrWhiteSpace(request.ModelId) ? request.ModelId
            : !string.IsNullOrWhiteSpace(request.ModelName) ? request.ModelName
            : "unknown";
        return task + ":" + id.Trim();
    }

    /// <summary>Поточний бюджет пристрою (VRAM) або вільної RAM для запиту (без зміни стану).</summary>
    public GpuMemoryBudgetInfo GetBudget(GpuResidencyRequest? request = null)
    {
        var env = SafeEnvironment();
        lock (_lock)
        {
            return ComputeBudgetLocked(env, request, preferGpu: false);
        }
    }

    /// <summary>
    /// Допуск моделі до пам'яті: якщо повний слід не вміщується в бюджет, спершу безпечно вивантажуються
    /// простоюючі моделі (LRU, лише не зайняті). Зайняті моделі не вивантажуються; якщо після цього місця
    /// все одно недостатньо — допуск відхиляється (RESIDENCY_INSUFFICIENT_BUDGET) без звільнення зайнятих.
    /// </summary>
    public GpuResidencyAdmission Admit(GpuResidencyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var total = EffectiveTotal(request);
        var key = BuildKey(request);
        lock (_admitLock)
        {
            var evicted = new List<string>();
            var busy = new List<string>();
            for (var attempt = 0; attempt < 2; attempt++)
            {
                List<string> idleCandidates;
                lock (_lock)
                {
                    var env = SafeEnvironment();
                    var budget = ComputeBudgetLocked(env, request);
                    var existing = _entries.TryGetValue(key, out var own) ? own : null;
                    var usedWithoutOwn = UsedForGroupLocked(budget.Device, key);
                    var used = usedWithoutOwn + total;
                    if (budget.BudgetBytes is not ulong budgetBytes || used <= budgetBytes)
                    {
                        return new GpuResidencyAdmission
                        {
                            Allowed = true,
                            ReasonCode = GpuWave1Codes.ResidencyAdmitted,
                            Reason = budget.BudgetBytes is ulong b
                                ? $"повний слід {Mb(total)} вміщується в бюджет {Mb(b)} (зайнято резидентно {Mb(usedWithoutOwn)})."
                                : "бюджет пристрою невідомий — рішення про пам'ять ухвалює планувальник запуску.",
                            EvictedKeys = evicted,
                            BusyKeys = busy
                        };
                    }
                    busy = _entries.Values
                        .Where(e => e.Busy && !string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase) && SameGroup(e, budget.Device))
                        .Select(e => e.Key).ToList();
                    idleCandidates = _entries.Values
                        .Where(e => !e.Busy && e.State == GpuResidencyStates.Resident &&
                                    !string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase) && SameGroup(e, budget.Device))
                        .OrderBy(e => e.LastUsedAt)
                        .Select(e => e.Key).ToList();
                    if (attempt == 1 || idleCandidates.Count == 0)
                    {
                        var detail = busy.Count > 0
                            ? $"зайняті моделі не вивантажувалися: {string.Join(", ", busy)}."
                            : "простоюючих моделей для вивантаження немає.";
                        if (busy.Count > 0)
                        {
                            _unloadDeferredBusyCount += busy.Count;
                            foreach (var busyKey in busy)
                            {
                                if (_entries.TryGetValue(busyKey, out var busyEntry))
                                {
                                    busyEntry.ReasonCode = GpuWave1Codes.ModelBusyActiveRequests;
                                    busyEntry.LastUnloadResult = "DEFERRED (pressure)";
                                }
                            }
                            AddEventLocked($"residency: допуск {key} відкладено — зайняті моделі не вивантажувалися: {string.Join(", ", busy)}");
                        }
                        return new GpuResidencyAdmission
                        {
                            Allowed = false,
                            ReasonCode = GpuWave1Codes.ResidencyInsufficientBudget,
                            Reason = $"недостатньо пам'яті для {key}: потрібно {Mb(total)}, бюджет {Mb(budgetBytes)}, зайнято резидентно {Mb(usedWithoutOwn)}; {detail}",
                            EvictedKeys = evicted,
                            BusyKeys = busy
                        };
                    }
                }

                // Вивантаження простоюючих кандидатів (поза lock; RequestUnload сам перевіряє зайнятість).
                foreach (var candidate in idleCandidates)
                {
                    var result = RequestUnload(candidate, "тиск пам'яті: допуск " + key);
                    if (result.Unloaded) evicted.Add(candidate);
                }
            }
            return new GpuResidencyAdmission
            {
                Allowed = false, ReasonCode = GpuWave1Codes.ResidencyInsufficientBudget,
                Reason = "не вдалося звільнити достатньо пам'яті.", EvictedKeys = evicted, BusyKeys = busy
            };
        }
    }

    /// <summary>Реєструє резидентною модель після успішного запуску runtime; повертає ключ моделі.</summary>
    public string Register(GpuResidencyRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = BuildKey(request);
        var now = _clock();
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var entry))
            {
                entry = new ResidentEntry { Key = key };
                _entries[key] = entry;
            }
            entry.Request = request;
            entry.State = GpuResidencyStates.Resident;
            entry.LoadedAt = now;
            entry.LastUsedAt = now;
            entry.ReasonCode = GpuWave1Codes.ResidencyAdmitted;
            entry.LastUnloadResult = "";
            UpdatePeaksLocked();
            AddEventLocked($"residency: {key} зареєстровано ({request.Device}, {request.Backend}, gpuLayers={request.GpuLayers}, слід {Mb(EffectiveTotal(request))})");
        }
        return key;
    }

    /// <summary>Повідомлення про фактичне завершення runtime (зупинка/збій/fallback).</summary>
    public void MarkUnloaded(string key, string reason)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_lock)
        {
            if (!_entries.Remove(key)) return;
            _unloadCompletedCount++;
            AddEventLocked($"residency: {key} знято з обліку ({reason})");
        }
    }

    /// <summary>
    /// Pin на час активного запиту/операції. Якщо модель у стані UNLOADING (очікує обробник), новий запит
    /// повертає її в RESIDENT — вивантаження буде відхилено обробником (ресурси не звільняться).
    /// </summary>
    public IDisposable? BeginRequest(string key, string operation)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var entry)) return null;
            entry.State = GpuResidencyStates.Resident;
            entry.ActiveRequests++;
            entry.LastUsedAt = _clock();
            return new Lease(this, key, operation, isOperation: false);
        }
    }

    /// <summary>Pin на час довгої фонової операції (напр., індексація); також блокує вивантаження.</summary>
    public IDisposable? BeginOperation(string key, string operation)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var entry)) return null;
            entry.State = GpuResidencyStates.Resident;
            entry.ActiveOperations++;
            entry.LastUsedAt = _clock();
            return new Lease(this, key, operation, isOperation: true);
        }
    }

    private void EndLease(string key, bool isOperation)
    {
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var entry)) return;
            if (isOperation) { if (entry.ActiveOperations > 0) entry.ActiveOperations--; }
            else { if (entry.ActiveRequests > 0) entry.ActiveRequests--; }
            entry.LastUsedAt = _clock();
        }
    }

    private sealed class Lease : IDisposable
    {
        private GpuMemoryResidency? _owner;
        private readonly string _key;
        private readonly bool _isOperation;
        public Lease(GpuMemoryResidency owner, string key, string operation, bool isOperation)
        {
            _owner = owner; _key = key; _isOperation = isOperation; _ = operation;
        }
        public void Dispose()
        {
            var owner = Interlocked.Exchange(ref _owner, null);
            owner?.EndLease(_key, _isOperation);
        }
    }

    /// <summary>
    /// Безпечне вивантаження конкретної моделі. Якщо є активні операції/запити — повертає Deferred
    /// (MODEL_BUSY_ACTIVE_REQUESTS), модель лишається резидентною, обробник не викликається.
    /// </summary>
    public GpuResidencyUnloadResult RequestUnload(string key, string reason)
    {
        if (string.IsNullOrWhiteSpace(key))
            return new GpuResidencyUnloadResult { Unloaded = false, ReasonCode = GpuWave1Codes.None, Reason = "порожній ключ моделі." };
        Func<string, string, bool>? handler;
        int requests;
        int operations;
        lock (_lock)
        {
            if (!_entries.TryGetValue(key, out var entry))
                return new GpuResidencyUnloadResult { Unloaded = false, ReasonCode = GpuWave1Codes.ResidencyUnloaded, Reason = "модель не є резидентною.", Key = key };
            if (entry.Busy)
            {
                requests = entry.ActiveRequests;
                operations = entry.ActiveOperations;
                _unloadDeferredBusyCount++;
                entry.ReasonCode = GpuWave1Codes.ModelBusyActiveRequests;
                entry.LastUnloadResult = $"DEFERRED ({reason})";
                AddEventLocked($"residency: вивантаження {key} ВІДКЛАДЕНО — модель зайнята (запитів {requests}, операцій {operations}); ресурси не звільнялися");
                return new GpuResidencyUnloadResult
                {
                    Unloaded = false, Deferred = true, ReasonCode = GpuWave1Codes.ModelBusyActiveRequests,
                    Reason = $"модель зайнята: активних запитів {requests}, активних операцій {operations}; ресурси не звільнялися ({reason}).",
                    Key = key
                };
            }
            entry.State = GpuResidencyStates.Unloading;
            entry.LastUnloadResult = "UNLOADING";
            _unloadHandlers.TryGetValue(entry.Request.TaskType, out handler);
        }

        var ok = true;
        string? failure = null;
        if (handler is not null)
        {
            try { ok = handler(key, reason); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                ok = false;
                failure = ex.GetType().Name + ": " + ex.Message;
            }
        }

        lock (_lock)
        {
            _entries.TryGetValue(key, out var entry);
            if (!ok)
            {
                if (entry is not null)
                {
                    entry.State = GpuResidencyStates.Resident;
                    entry.ReasonCode = GpuWave1Codes.ModelBusyActiveRequests;
                    entry.LastUnloadResult = "DEFERRED_BY_HANDLER";
                }
                _unloadDeferredBusyCount++;
                AddEventLocked($"residency: вивантаження {key} відхилено обробником (модель зайнята або runtime не зупинено); ресурси не звільнялися" +
                               (failure is null ? "" : $" [{failure}]"));
                return new GpuResidencyUnloadResult
                {
                    Unloaded = false, Deferred = true, ReasonCode = GpuWave1Codes.ModelBusyActiveRequests,
                    Reason = failure is null
                        ? $"runtime не зупинено (модель зайнята активною операцією/запитами); ресурси не звільнялися ({reason})."
                        : $"помилка вивантаження: {failure}; ресурси не звільнялися ({reason}).",
                    Key = key
                };
            }
            // Обробник міг викликати MarkUnloaded; якщо ні — прибираємо запис тут.
            if (entry is not null && _entries.ContainsKey(key))
            {
                _entries.Remove(key);
                _unloadCompletedCount++;
                AddEventLocked($"residency: {key} вивантажено ({reason})");
            }
            return new GpuResidencyUnloadResult
            {
                Unloaded = true, Deferred = false, ReasonCode = GpuWave1Codes.ResidencyUnloaded,
                Reason = $"модель вивантажено ({reason}).", Key = key
            };
        }
    }

    /// <summary>Вивантажує всі простоюючі моделі (тиск пам'яті); зайняті не чіпаються. Повертає кількість вивантажених.</summary>
    public int ReleaseIdle(string reason)
    {
        List<string> idleKeys;
        List<string> busyKeys;
        lock (_lock)
        {
            idleKeys = _entries.Values
                .Where(e => !e.Busy && e.State == GpuResidencyStates.Resident)
                .OrderBy(e => e.LastUsedAt)
                .Select(e => e.Key).ToList();
            busyKeys = _entries.Values.Where(e => e.Busy).Select(e => e.Key).ToList();
            if (busyKeys.Count > 0)
            {
                _unloadDeferredBusyCount += busyKeys.Count;
                foreach (var busyKey in busyKeys)
                {
                    if (!_entries.TryGetValue(busyKey, out var busyEntry)) continue;
                    busyEntry.ReasonCode = GpuWave1Codes.ModelBusyActiveRequests;
                    busyEntry.LastUnloadResult = $"DEFERRED ({reason})";
                }
                AddEventLocked($"residency: вивантаження простоюючих моделей — зайняті не чіпалися: {string.Join(", ", busyKeys)}");
            }
        }
        var released = 0;
        foreach (var key in idleKeys)
            if (RequestUnload(key, reason).Unloaded) released++;
        return released;
    }

    /// <summary>Знімок резидентної пам'яті для /gpu memory, WEB і журналу.</summary>
    public GpuResidencySnapshot Snapshot()
    {
        var env = SafeEnvironment();
        lock (_lock)
        {
            var models = _entries.Values
                .OrderBy(e => e.LoadedAt)
                .Select(e => new GpuResidentModelInfo
                {
                    Key = e.Key, TaskType = e.Request.TaskType, ModelId = e.Request.ModelId, ModelName = e.Request.ModelName,
                    Device = e.Request.Device, Backend = e.Request.Backend, Mode = e.Request.Mode,
                    GpuLayers = e.Request.GpuLayers, TotalLayers = e.Request.TotalLayers,
                    State = e.State, Pinned = e.Busy, ActiveOperations = e.ActiveOperations, ActiveRequests = e.ActiveRequests,
                    WeightsBytes = e.Request.WeightsBytes, OverheadBytes = e.Request.OverheadBytes,
                    TotalBytes = EffectiveTotal(e.Request),
                    FootprintFormula = $"weights {Mb(e.Request.WeightsBytes)} + runtime/batch/KV overhead {Mb(e.Request.OverheadBytes)} = {Mb(EffectiveTotal(e.Request))}",
                    LoadedAt = e.LoadedAt, LastUsedAt = e.LastUsedAt, ReasonCode = e.ReasonCode, LastUnloadResult = e.LastUnloadResult
                })
                .ToList();
            return new GpuResidencySnapshot
            {
                GeneratedAt = _clock().ToString("O", CultureInfo.InvariantCulture),
                Budget = ComputeBudgetLocked(env, null, preferGpu: true),
                Models = models,
                PeakResidentBytes = _peakResidentBytes,
                PeakRamMb = Math.Round(_peakRamMb, 1),
                PeakVramMb = Math.Round(_peakVramMb, 1),
                UnloadDeferredBusyCount = _unloadDeferredBusyCount,
                UnloadCompletedCount = _unloadCompletedCount,
                RecentEvents = _events.TakeLast(20).ToList()
            };
        }
    }

    // ==================== внутрішнє ====================

    private GpuResidencyEnvironment SafeEnvironment()
    {
        try { return _environment() ?? new GpuResidencyEnvironment(); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new GpuResidencyEnvironment();
        }
    }

    private static ulong EffectiveTotal(GpuResidencyRequest r)
    {
        if (r.TotalBytes > 0) return r.TotalBytes;
        return r.WeightsBytes + r.OverheadBytes;
    }

    private static bool IsGpuRequest(GpuResidencyRequest r) =>
        r.GpuLayers > 0 || string.Equals(r.Mode, GpuModes.Gpu, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(r.Mode, GpuModes.CpuGpu, StringComparison.OrdinalIgnoreCase);

    private static bool SameGroup(ResidentEntry e, string group)
    {
        var gpu = IsGpuRequest(e.Request);
        if (string.Equals(group, "CPU", StringComparison.OrdinalIgnoreCase)) return !gpu;
        return gpu;
    }

    private ulong UsedForGroupLocked(string group, string excludeKey)
    {
        ulong used = 0;
        foreach (var e in _entries.Values)
        {
            if (string.Equals(e.Key, excludeKey, StringComparison.OrdinalIgnoreCase)) continue;
            if (SameGroup(e, group)) used += EffectiveTotal(e.Request);
        }
        return used;
    }

    private GpuMemoryBudgetInfo ComputeBudgetLocked(GpuResidencyEnvironment env, GpuResidencyRequest? request, bool preferGpu = false)
    {
        var gpu = request is not null ? IsGpuRequest(request) : preferGpu && env.Devices.Any(d => d.IsGpu);
        var device = gpu ? ResolveGpuDevice(env, request?.Device ?? "") : "CPU";
        ulong? total = null;
        ulong reserve = 0;
        string source = "";
        ulong? budget = null;
        if (gpu)
        {
            var dev = env.Devices.FirstOrDefault(d => d.IsGpu && string.Equals(d.Name, device, StringComparison.OrdinalIgnoreCase))
                      ?? env.Devices.FirstOrDefault(d => d.IsGpu);
            if (dev is not null)
            {
                device = dev.Name;
                total = dev.TotalBytes;
                reserve = dev.ReserveBytes > 0 ? dev.ReserveBytes : (dev.TotalBytes is ulong t ? Math.Max(64UL * 1024 * 1024, t / 10) : 0);
                source = dev.Source;
                if (total is ulong tv && tv > 0) budget = tv > reserve ? tv - reserve : 0;
            }
        }
        else
        {
            var avail = env.AvailableRamGb > 0 ? (ulong)Math.Min(ulong.MaxValue, env.AvailableRamGb * 1073741824d) : (ulong?)null;
            total = env.TotalRamGb > 0 ? (ulong)Math.Min(ulong.MaxValue, env.TotalRamGb * 1073741824d) : null;
            budget = avail;
            source = "available-ram";
            device = "CPU";
        }
        var used = UsedForGroupLocked(device, "");
        ulong? free = budget is ulong b ? (b > used ? b - used : 0) : null;
        return new GpuMemoryBudgetInfo
        {
            Device = device,
            TotalBytes = total,
            ReserveBytes = reserve,
            BudgetBytes = budget,
            UsedByResidentsBytes = used,
            FreeForNewBytes = free,
            Source = source,
            TotalRamGb = env.TotalRamGb,
            AvailableRamGb = env.AvailableRamGb,
            ModelsFootprintGb = env.ModelsFootprintGb
        };
    }

    private static string ResolveGpuDevice(GpuResidencyEnvironment env, string device)
    {
        var gpuDevices = env.Devices.Where(d => d.IsGpu).ToList();
        if (gpuDevices.Count == 0) return string.IsNullOrWhiteSpace(device) ? "GPU" : device;
        if (!string.IsNullOrWhiteSpace(device))
        {
            var exact = gpuDevices.FirstOrDefault(d => string.Equals(d.Name, device, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact.Name;
            var partial = gpuDevices.FirstOrDefault(d =>
                d.Name.Contains(device, StringComparison.OrdinalIgnoreCase) || device.Contains(d.Name, StringComparison.OrdinalIgnoreCase));
            if (partial is not null) return partial.Name;
        }
        return gpuDevices[0].Name;
    }

    private void UpdatePeaksLocked()
    {
        ulong resident = 0, vram = 0, ram = 0;
        foreach (var e in _entries.Values)
        {
            var total = EffectiveTotal(e.Request);
            resident += total;
            if (IsGpuRequest(e.Request)) vram += total; else ram += total;
        }
        if (resident > _peakResidentBytes) _peakResidentBytes = resident;
        var vramMb = vram / 1048576.0;
        var ramMb = ram / 1048576.0;
        if (vramMb > _peakVramMb) _peakVramMb = vramMb;
        if (ramMb > _peakRamMb) _peakRamMb = ramMb;
    }

    private void AddEventLocked(string text)
    {
        _events.Add($"[{_clock():HH:mm:ss}] {text}");
        if (_events.Count > 200) _events.RemoveRange(0, _events.Count - 200);
    }

    private static string Mb(ulong bytes) => (bytes / 1048576.0).ToString("0.#", CultureInfo.InvariantCulture) + " МБ";
}
