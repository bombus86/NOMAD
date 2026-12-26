using System.Text.Json.Nodes;

namespace Nomad.Chat.Tools;

/// <summary>
/// Перевірка вхідних параметрів за InputSchema опису інструмента (ADVANCED-01E §14 крок 6).
/// Строга: невідомі параметри, відсутні обов'язкові, неправильні типи, завеликі значення та недопустимі
/// значення відхиляються з кодом INVALID_PARAMETERS. Додаткові перевірки інструмента — в ITool.Validate.
/// </summary>
public sealed class ToolValidator : IToolValidator
{
    public ToolValidationResult Validate(ToolDescriptor descriptor, JsonObject? parameters)
    {
        var errors = new List<string>();
        var schema = descriptor.InputSchema ?? Array.Empty<ToolParameterDescriptor>();
        var known = schema.Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        parameters ??= new JsonObject();

        foreach (var key in parameters.Select(kv => kv.Key))
        {
            if (!known.Contains(key))
                errors.Add($"Невідомий параметр '{key}'.");
        }

        foreach (var p in schema)
        {
            var present = parameters.TryGetPropertyValue(p.Name, out var node) && node is not null;
            if (!present)
            {
                if (p.Required) errors.Add($"Відсутній обов'язковий параметр '{p.Name}'.");
                continue;
            }
            if (node is not JsonValue value)
            {
                errors.Add($"Параметр '{p.Name}' має неправильний тип (очікується {p.Type}).");
                continue;
            }

            switch (p.Type)
            {
                case "string":
                {
                    if (!value.TryGetValue<string>(out var s))
                    {
                        errors.Add($"Параметр '{p.Name}' має бути рядком.");
                        break;
                    }
                    if (p.MaxLength is int max && s.Length > max)
                        errors.Add($"Параметр '{p.Name}' задовгий: максимум {max} символів (отримано {s.Length}).");
                    if (p.AllowedValues is { Count: > 0 } allowed && !allowed.Contains(s, StringComparer.OrdinalIgnoreCase))
                        errors.Add($"Параметр '{p.Name}' має недопустиме значення '{s}'. Дозволено: {string.Join(", ", allowed)}.");
                    break;
                }
                case "integer":
                {
                    long? number = null;
                    if (value.TryGetValue<long>(out var l)) number = l;
                    else if (value.TryGetValue<double>(out var d) && Math.Abs(d - Math.Round(d)) < 0.0001) number = (long)d;
                    if (number is null)
                    {
                        errors.Add($"Параметр '{p.Name}' має бути цілим числом.");
                        break;
                    }
                    if (p.Min is int min && number < min)
                        errors.Add($"Параметр '{p.Name}' має бути не менше {min} (отримано {number}).");
                    if (p.Max is int max && number > max)
                        errors.Add($"Параметр '{p.Name}' має бути не більше {max} (отримано {number}).");
                    break;
                }
                case "boolean":
                {
                    if (!value.TryGetValue<bool>(out _))
                        errors.Add($"Параметр '{p.Name}' має бути true або false.");
                    break;
                }
                default:
                    errors.Add($"Параметр '{p.Name}' має непідтримуваний тип схеми '{p.Type}'.");
                    break;
            }
        }

        if (errors.Count == 0) return ToolValidationResult.Success;
        return ToolValidationResult.Fail(ToolErrorCodes.InvalidParameters,
            $"Некоректні параметри інструмента {descriptor.ToolId}: {string.Join(" ", errors)}", errors.ToArray());
    }
}
