using System.Diagnostics;
using Nomad.Core.Configuration;
using Nomad.Core.Logging;

namespace Nomad.Chat.Translation;

/// <summary>
/// Translation Router (ADVANCED-01D §6): перевіряє параметри запиту, визначає вихідну мову (auto),
/// перевіряє доступність і вибирає сумісний рушій, керує захистом фрагментів, поділом великих
/// текстів, лімітом одночасних запитів, тайм-аутом і скасуванням, перевіряє результат і повертає
/// структуровану відповідь. Самостійно моделі не завантажує; журналює лише технічні метадані.
/// </summary>
public sealed class TranslationRouter
{
    private readonly TranslationConfig _config;
    private readonly INomadLog _log;
    private readonly IReadOnlyList<ITranslationEngine> _engines;
    private readonly Func<TranslationGlossary> _glossaryProvider;
    private readonly SemaphoreSlim _gate;

    public TranslationRouter(TranslationConfig config, INomadLog log, IReadOnlyList<ITranslationEngine> engines,
        Func<TranslationGlossary>? glossaryProvider = null)
    {
        _config = config;
        _log = log;
        _engines = engines;
        _glossaryProvider = glossaryProvider ?? (() => TranslationGlossary.Empty);
        _gate = new SemaphoreSlim(Math.Clamp(config.MaxConcurrentRequests, 1, 8), Math.Clamp(config.MaxConcurrentRequests, 1, 8));
    }

    public IReadOnlyList<ITranslationEngine> Engines => _engines;
    public TranslationGlossary Glossary => _glossaryProvider();

    public static string NormalizeLanguage(string? raw)
    {
        var v = (raw ?? "").Trim();
        if (v.Length == 0) return "";
        if (v.Equals(ChatLanguages.Auto, StringComparison.OrdinalIgnoreCase)) return ChatLanguages.Auto;
        return ChatLanguages.Normalize(v);
    }

    public async Task<TranslationOutcome> TranslateAsync(TranslationInput input, CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var text = input.Text ?? "";
        var target = ChatLanguages.Ukrainian;
        var source = "und";
        var enginePolicy = "auto";

        TranslationOutcome Fail(string status, string message, string engine = "none", string? sourceLang = null,
            string? targetLang = null, LanguageDetectionResult? detection = null, IReadOnlyList<string>? warnings = null,
            IReadOnlyList<TranslationFragmentFailure>? failures = null, int chunks = 0) => new()
        {
            Success = false,
            Status = status,
            TranslatedText = null,
            SourceLanguage = sourceLang ?? source,
            TargetLanguage = targetLang ?? target,
            Engine = engine,
            Message = message,
            Detection = detection,
            Warnings = warnings ?? Array.Empty<string>(),
            FailedFragments = failures ?? Array.Empty<TranslationFragmentFailure>(),
            Chunks = chunks,
            DurationMs = sw.ElapsedMilliseconds,
            ResolvedBy = input.TargetLanguage is { Length: > 0 } ? "explicit" : null
        };

        if (!_config.Enabled)
        {
            _log.Info("translation", "Операцію відхилено: модуль перекладу вимкнено (DISABLED).");
            return Fail(TranslationOutcomeStatuses.Disabled, "Модуль перекладу вимкнено в конфігурації (translation.enabled=false).");
        }

        if (string.IsNullOrWhiteSpace(text))
            return Fail(TranslationOutcomeStatuses.EmptyText, "Текст для перекладу порожній.");

        if (text.Length > _config.MaxInputCharacters)
            return Fail(TranslationOutcomeStatuses.TextTooLong,
                $"Текст задовгий для перекладу: {text.Length} символів, максимум {_config.MaxInputCharacters}.");

        // Цільова мова.
        var targetRaw = input.TargetLanguage;
        var targetNorm = NormalizeLanguage(targetRaw);
        if (targetNorm.Length == 0)
        {
            if (string.IsNullOrWhiteSpace(targetRaw))
            {
                targetNorm = NormalizeLanguage(_config.DefaultTargetLanguage);
                if (targetNorm.Length == 0) targetNorm = ChatLanguages.Ukrainian;
            }
            else
            {
                return Fail(TranslationOutcomeStatuses.UnsupportedLanguage, $"Непідтримувана цільова мова: «{targetRaw}». Дозволено: uk, ru, en.");
            }
        }
        if (targetNorm == ChatLanguages.Auto)
            return Fail(TranslationOutcomeStatuses.UnsupportedLanguage, "Цільова мова має бути конкретною (uk, ru або en), а не auto.");
        if (!ChatLanguages.IsSupported(targetNorm))
            return Fail(TranslationOutcomeStatuses.UnsupportedLanguage, $"Непідтримувана цільова мова: «{targetRaw}». Дозволено: uk, ru, en.");
        target = targetNorm;

        // Вихідна мова.
        var sourceRaw = input.SourceLanguage;
        var sourceNorm = NormalizeLanguage(sourceRaw);
        if (sourceNorm.Length == 0)
        {
            if (string.IsNullOrWhiteSpace(sourceRaw))
            {
                sourceNorm = NormalizeLanguage(_config.DefaultSourceLanguage);
                if (sourceNorm.Length == 0) sourceNorm = ChatLanguages.Auto;
            }
            else
            {
                return Fail(TranslationOutcomeStatuses.UnsupportedLanguage, $"Непідтримувана вихідна мова: «{sourceRaw}». Дозволено: auto, uk, ru, en.");
            }
        }
        if (sourceNorm != ChatLanguages.Auto && !ChatLanguages.IsSupported(sourceNorm))
            return Fail(TranslationOutcomeStatuses.UnsupportedLanguage, $"Непідтримувана вихідна мова: «{sourceRaw}». Дозволено: auto, uk, ru, en.");

        // Політика рушія.
        var policyRaw = string.IsNullOrWhiteSpace(input.Engine) ? _config.DefaultEngine : input.Engine!;
        enginePolicy = policyRaw.Trim().ToLowerInvariant();
        if (enginePolicy is not ("auto" or "local-llm" or "none"))
            return Fail(TranslationOutcomeStatuses.Error, $"Невідомий рушій перекладу: «{policyRaw}». Дозволено: auto, local-llm, none.");

        _log.Info("translation", $"Старт перекладу: довжина {text.Length}, мова {sourceNorm} → {target}, політика рушія {enginePolicy}.");

        // Визначення вихідної мови.
        LanguageDetectionResult? detection = null;
        var warnings = new List<string>();
        if (sourceNorm == ChatLanguages.Auto)
        {
            detection = TranslationLanguageDetector.Detect(text);
            _log.Info("translation", $"Визначення мови: {detection.Language} ({detection.ConfidenceName}), " +
                                     $"неоднозначність={detection.Ambiguous}, змішаний={detection.Mixed}, причина={detection.Reason}.");
            if (detection.Language == "und")
            {
                var reason = detection.Reason switch
                {
                    "code_like" => "Текст схожий на код, команду або структуровані дані — мову не визначено. Вкажіть вихідну мову явно.",
                    "technical_only" => "Текст містить лише технічні терміни або позначення — мову не визначено. Вкажіть вихідну мову явно.",
                    "ambiguous_cyrillic" => "Кириличний текст неоднозначний між українською та російською. Вкажіть вихідну мову явно.",
                    "ambiguous_single_token" => "Одне коротке слово або термін не дає змоги надійно визначити мову. Вкажіть вихідну мову явно.",
                    _ => "Недостатньо даних для визначення мови тексту. Вкажіть вихідну мову явно."
                };
                _log.Warn("translation", $"Переклад не виконано: мову не визначено (причина {detection.Reason}).");
                return Fail(TranslationOutcomeStatuses.AmbiguousLanguage, reason, sourceLang: "und", detection: detection,
                    warnings: new[] { TranslationWarnings.LanguageAmbiguous });
            }
            source = detection.Language;
            if (detection.Ambiguous) warnings.Add(TranslationWarnings.LanguageAmbiguous);
            if (detection.Mixed) warnings.Add(TranslationWarnings.LanguageMixed);
            if (detection.IsCodeLike) warnings.Add(TranslationWarnings.CodeLikeText);
        }
        else
        {
            source = sourceNorm;
        }

        // Однакова вихідна й цільова мова — повертаємо оригінал без обробки (§3.1).
        if (source == target)
        {
            warnings.Add(TranslationWarnings.SameLanguage);
            _log.Info("translation", $"Мови збігаються ({source}): оригінал повернуто без змін, тривалість {sw.ElapsedMilliseconds} мс.");
            return new TranslationOutcome
            {
                Success = true,
                Status = TranslationOutcomeStatuses.Success,
                TranslatedText = text,
                SourceLanguage = source,
                TargetLanguage = target,
                Engine = "none",
                SameLanguage = true,
                Detection = detection,
                Warnings = warnings,
                Message = "Мова оригіналу й цільова мова збігаються: текст повернуто без змін.",
                DurationMs = sw.ElapsedMilliseconds,
                ResolvedBy = input.TargetLanguage is { Length: > 0 } ? "explicit" : null
            };
        }

        // Вибір рушія.
        if (enginePolicy == "none")
        {
            _log.Warn("translation", "Рушій перекладу вимкнено політикою none.");
            return Fail(TranslationOutcomeStatuses.EngineUnavailable,
                "Машинний переклад вимкнено (translation.defaultEngine=none). Доступні лише визначення мови та переклад однаковою мовою.",
                warnings: warnings, detection: detection);
        }

        var candidates = _engines.Where(e => e.Supports(source, target)).ToList();
        if (enginePolicy == "local-llm")
            candidates = candidates.Where(e => e.Id == LocalLlmTranslationEngine.EngineId).ToList();

        ITranslationEngine? engine = null;
        foreach (var candidate in candidates)
        {
            string status;
            try { status = candidate.Status; }
            catch { status = TranslationStates.Error; }
            if (status == TranslationStates.Available)
            {
                engine = candidate;
                break;
            }
        }

        if (engine is null)
        {
            var details = candidates.Count == 0
                ? "жоден зареєстрований рушій не підтримує цей напрямок"
                : string.Join("; ", candidates.Select(e => $"{e.Id}: {SafeStatus(e)} — {SafeDetail(e)}"));
            _log.Warn("translation", $"Рушій перекладу недоступний для {source}->{target}: {details}");
            var detailsText = details.TrimEnd().TrimEnd('.');
            return Fail(TranslationOutcomeStatuses.EngineUnavailable,
                $"Рушій перекладу недоступний (TRANSLATION_ENGINE_UNAVAILABLE): {detailsText}. Текст не змінено.",
                engine: candidates.FirstOrDefault()?.Id ?? "none", warnings: warnings, detection: detection);
        }

        _log.Info("translation", $"Обрано рушій: {engine.Id} ({engine.Kind}) для {source}->{target}.");

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(_config.TimeoutSeconds, 5, 120)));
        var token = timeoutCts.Token;
        var acquired = false;
        try
        {
            var waitMs = Math.Min(2000, Math.Clamp(_config.TimeoutSeconds, 5, 120) * 1000);
            acquired = await _gate.WaitAsync(waitMs, token).ConfigureAwait(false);
            if (!acquired)
            {
                _log.Warn("translation", $"Перекладач зайнятий: ліміт одночасних запитів {_config.MaxConcurrentRequests}.");
                return Fail(TranslationOutcomeStatuses.Busy,
                    $"Перекладач зайнятий: досягнуто ліміт одночасних запитів ({_config.MaxConcurrentRequests}). Спробуйте пізніше.",
                    engine.Id, warnings: warnings, detection: detection);
            }

            var outcome = await TranslateCoreAsync(text, source, target, engine, detection, warnings, input, sw, token)
                .ConfigureAwait(false);
            return outcome;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _log.Info("translation", $"Переклад скасовано користувачем ({source}->{target}, {sw.ElapsedMilliseconds} мс).");
            return Fail(TranslationOutcomeStatuses.Cancelled, "Переклад скасовано. NOMAD продовжує працювати.", engine.Id,
                warnings: warnings, detection: detection);
        }
        catch (OperationCanceledException)
        {
            _log.Warn("translation", $"Тайм-аут перекладу ({_config.TimeoutSeconds} с, {source}->{target}, рушій {engine.Id}).");
            return Fail(TranslationOutcomeStatuses.Timeout,
                $"Переклад перевищив тайм-аут ({_config.TimeoutSeconds} с). Текст не змінено.",
                engine.Id, warnings: warnings, detection: detection);
        }
        finally
        {
            if (acquired) _gate.Release();
        }
    }

    private async Task<TranslationOutcome> TranslateCoreAsync(string text, string source, string target,
        ITranslationEngine engine, LanguageDetectionResult? detection, List<string> warnings,
        TranslationInput input, Stopwatch sw, CancellationToken token)
    {
        var glossary = _glossaryProvider();
        var protector = new TranslationTextProtector(glossary, _config.PreserveCode, _config.PreserveFormatting);
        var protectedText = protector.Protect(text, source, target);

        var chunks = TranslationTextChunker.Split(protectedText.Text, Math.Clamp(_config.ChunkCharacters, 200, 8000));
        if (chunks.Count > 1) warnings.Add(TranslationWarnings.Chunked);
        if (protectedText.Fragments.Any(f => f.Kind == "glossary")) warnings.Add(TranslationWarnings.GlossaryApplied);

        TranslationOutcome MakeFail(string status, string message, IReadOnlyList<TranslationFragmentFailure>? failures = null,
            string? engineId = null) => new()
        {
            Success = false,
            Status = status,
            TranslatedText = null,
            SourceLanguage = source,
            TargetLanguage = target,
            Engine = engineId ?? engine.Id,
            Message = message,
            Detection = detection,
            Warnings = warnings.ToArray(),
            FailedFragments = failures ?? Array.Empty<TranslationFragmentFailure>(),
            Chunks = chunks.Count,
            DurationMs = sw.ElapsedMilliseconds,
            ResolvedBy = input.TargetLanguage is { Length: > 0 } ? "explicit" : null
        };

        var translatedChunks = new List<string>(chunks.Count);
        for (var i = 0; i < chunks.Count; i++)
        {
            var chunk = chunks[i];
            var (lead, core, trail) = SplitEdgeWhitespace(chunk);
            if (core.Length == 0)
            {
                translatedChunks.Add(chunk);
                continue;
            }

            TranslationEngineResponse response;
            try
            {
                response = await engine.TranslateAsync(new TranslationEngineRequest(core, source, target), token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.Warn("translation", $"Помилка рушія {engine.Id} на фрагменті {i + 1}/{chunks.Count} ({ex.GetType().Name}).");
                response = new TranslationEngineResponse(false, null, TranslationOutcomeStatuses.Error,
                    "Внутрішня помилка рушія перекладу.", engine.Id);
            }

            if (!response.Success || string.IsNullOrWhiteSpace(response.TranslatedText))
            {
                var reason = string.IsNullOrWhiteSpace(response.ErrorCode) ? TranslationOutcomeStatuses.Error : response.ErrorCode!;
                var failures = new List<TranslationFragmentFailure> { new(i + 1, chunks.Count, reason) };
                for (var j = i + 1; j < chunks.Count; j++)
                    failures.Add(new TranslationFragmentFailure(j + 1, chunks.Count, TranslationWarnings.FragmentNotAttempted));
                warnings.Add(TranslationWarnings.FragmentFailed);

                var anySucceeded = i > 0;
                var status = anySucceeded ? TranslationOutcomeStatuses.Partial : reason;
                string message;
                if (anySucceeded)
                {
                    var notTranslated = string.Join(", ", failures.Select(f => f.Index));
                    message = $"Частковий переклад: перекладено {i} з {chunks.Count} фрагментів; не перекладено фрагменти: {notTranslated}. " +
                              $"Причина (фрагмент {i + 1}): {reason}." + (string.IsNullOrWhiteSpace(response.ErrorMessage) ? "" : " " + response.ErrorMessage);
                }
                else
                {
                    message = chunks.Count > 1
                        ? $"Фрагмент 1 з {chunks.Count} не перекладено ({reason})." + (string.IsNullOrWhiteSpace(response.ErrorMessage) ? "" : " " + response.ErrorMessage)
                        : (string.IsNullOrWhiteSpace(response.ErrorMessage) ? $"Переклад не виконано ({reason})." : response.ErrorMessage);
                }

                _log.Warn("translation", $"Переклад не завершено: {source}->{target}, рушій {engine.Id}, фрагмент {i + 1}/{chunks.Count}, причина {reason}, тривалість {sw.ElapsedMilliseconds} мс.");
                return MakeFail(status, message, failures);
            }

            var translated = response.TranslatedText!.Trim();

            // Крок 8 «Перевірити результат»: мова виводу й захищені фрагменти. Для машинних рушіїв
            // (RequiresResultVerification) — одна повторна спроба з коригуванням; якщо мова виводу
            // знову не цільова, повертаємо контрольовану помилку (не видаємо неправильний переклад).
            if (engine.RequiresResultVerification)
            {
                var verdict = TranslationResultVerifier.Verify(core, translated, target);
                if (!verdict.Ok)
                {
                    _log.Info("translation", $"Результат рушія {engine.Id} не пройшов перевірку (фрагмент {i + 1}/{chunks.Count}, причина {verdict.Reason}); виконується одна повторна спроба з коригуванням.");
                    TranslationEngineResponse retry;
                    try
                    {
                        retry = await engine.TranslateAsync(new TranslationEngineRequest(core, source, target, verdict.Correction), token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _log.Warn("translation", $"Помилка рушія {engine.Id} на повторній спробі фрагмента {i + 1}/{chunks.Count} ({ex.GetType().Name}).");
                        retry = new TranslationEngineResponse(false, null, TranslationOutcomeStatuses.Error,
                            "Внутрішня помилка рушія перекладу.", engine.Id);
                    }

                    if (retry.Success && !string.IsNullOrWhiteSpace(retry.TranslatedText))
                    {
                        var retried = retry.TranslatedText!.Trim();
                        var second = TranslationResultVerifier.Verify(core, retried, target);
                        if (second.Ok)
                        {
                            translated = retried;
                        }
                        else if (second.Reason == TranslationResultVerifier.ReasonOutputLanguage)
                        {
                            warnings.Add(TranslationWarnings.OutputLanguageMismatch);
                            _log.Warn("translation", $"Переклад відхилено: рушій повернув текст не цільовою мовою (цільова {target}), {source}->{target}, рушій {engine.Id}, фрагмент {i + 1}/{chunks.Count}.");
                            return MakeFail(TranslationOutcomeStatuses.WrongOutputLanguage,
                                $"Переклад не прийнято: рушій повернув текст не цільовою мовою (цільова — {target}). Текст не змінено.");
                        }
                        else
                        {
                            // Маркери так і не відновлено — лишаємо текст, фінальна перевірка нижче
                            // поверне PROTECTED_FRAGMENT_LOST із точним переліком втрачених фрагментів.
                            translated = retried;
                        }
                    }
                    else if (verdict.Reason == TranslationResultVerifier.ReasonOutputLanguage)
                    {
                        warnings.Add(TranslationWarnings.OutputLanguageMismatch);
                        _log.Warn("translation", $"Переклад відхилено: рушій повернув текст не цільовою мовою (цільова {target}), {source}->{target}, рушій {engine.Id}, фрагмент {i + 1}/{chunks.Count}.");
                        return MakeFail(TranslationOutcomeStatuses.WrongOutputLanguage,
                            $"Переклад не прийнято: рушій повернув текст не цільовою мовою (цільова — {target}). Текст не змінено.");
                    }
                    // Інакше (втрачено маркери, повторна спроба не вдалася) — фінальна перевірка
                    // захищених фрагментів нижче відхилить результат як PROTECTED_FRAGMENT_LOST.
                }
            }

            translatedChunks.Add(lead + translated + trail);
        }

        var joined = string.Concat(translatedChunks);
        var restored = protectedText.Restore(joined, out var lost);
        if (lost.Count > 0)
        {
            warnings.Add(TranslationWarnings.ProtectedFragmentLost);
            _log.Warn("translation", $"Переклад відхилено: втрачено захищені фрагменти ({lost.Count} з {protectedText.FragmentCount}), {source}->{target}, рушій {engine.Id}.");
            return MakeFail(TranslationOutcomeStatuses.ProtectedFragmentLost,
                $"Переклад не прийнято: втрачено захищені фрагменти ({lost.Count} з {protectedText.FragmentCount}). Текст не змінено.");
        }

        if (restored.Trim().Length == 0)
        {
            _log.Warn("translation", $"Рушій {engine.Id} повернув порожній результат ({source}->{target}).");
            return MakeFail(TranslationOutcomeStatuses.Error, "Рушій перекладу повернув порожній результат. Текст не змінено.");
        }

        if (string.Equals(restored, text, StringComparison.Ordinal))
            warnings.Add(TranslationWarnings.TranslationUnchanged);

        _log.Info("translation", $"Переклад завершено: {source}->{target}, рушій {engine.Id}, фрагментів {chunks.Count}, " +
                                 $"довжина {text.Length}→{restored.Length}, тривалість {sw.ElapsedMilliseconds} мс.");

        return new TranslationOutcome
        {
            Success = true,
            Status = TranslationOutcomeStatuses.Success,
            TranslatedText = restored,
            SourceLanguage = source,
            TargetLanguage = target,
            Engine = engine.Id,
            Detection = detection,
            Warnings = warnings.ToArray(),
            Chunks = chunks.Count,
            DurationMs = sw.ElapsedMilliseconds,
            ResolvedBy = input.TargetLanguage is { Length: > 0 } ? "explicit" : null
        };
    }

    private static (string Lead, string Core, string Trail) SplitEdgeWhitespace(string value)
    {
        var start = 0;
        while (start < value.Length && char.IsWhiteSpace(value[start])) start++;
        if (start == value.Length) return (value, "", "");
        var end = value.Length;
        while (end > start && char.IsWhiteSpace(value[end - 1])) end--;
        return (value[..start], value[start..end], value[end..]);
    }

    private static string SafeStatus(ITranslationEngine engine)
    {
        try { return engine.Status; }
        catch { return TranslationStates.Error; }
    }

    private static string SafeDetail(ITranslationEngine engine)
    {
        try { return engine.StatusDetail; }
        catch { return ""; }
    }
}
