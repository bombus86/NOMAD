using System.Reflection;

namespace Nomad.Core;

/// <summary>Базова ідентичність продукту NOMAD ВІ 2.1.</summary>
public static class NomadInfo
{
    public const string ProductName = "NOMAD ВІ";
    public const string ShortName = "NOMAD";
    public const string Edition = "2.1";
    public const string Revision = "EMBEDDING-01";
    public const string RevisionCode = "R06_EMBEDDING";
    public const string Stage = "EMBEDDING";

    public static string Version { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        var asm = typeof(NomadInfo).Assembly;
        var informational = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
            return informational.Split('+')[0];
        return asm.GetName().Version?.ToString(3) ?? "0.0.0";
    }
}
