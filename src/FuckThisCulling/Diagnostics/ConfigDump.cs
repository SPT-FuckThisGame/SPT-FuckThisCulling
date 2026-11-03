using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Live <c>ConfigEntry</c> values of <see cref="PluginSettings"/> for provenance text and the census config hash.
/// Reflection runs once; per-capture reads only call the cached <see cref="PropertyInfo"/>.
/// </summary>
internal static class ConfigDump
{
    /// <summary>One <c>ConfigEntry</c> property of <see cref="PluginSettings"/> with the cached <c>Value</c> accessor of its entry type.</summary>
    internal readonly struct DumpedSetting
    {
        private readonly PropertyInfo _entry;
        private readonly PropertyInfo _value;

        /// <summary>Binds a settings property to its cached value accessor.</summary>
        /// <param name="entry">The <see cref="PluginSettings"/> property that holds the entry.</param>
        /// <param name="value">The <c>Value</c> property of the entry's <c>ConfigEntry&lt;T&gt;</c> type.</param>
        internal DumpedSetting(PropertyInfo entry, PropertyInfo value)
        {
            _entry = entry;
            _value = value;
        }

        /// <summary>Dump name: the <c>config.&lt;name&gt;=</c> provenance line key and the census filter name. It is persisted provenance; see <c>DumpName</c>.</summary>
        internal string Name => DumpName(_entry);

        /// <summary>Invariant-culture text of the entry's current value on <paramref name="settings"/>.</summary>
        /// <param name="settings">The settings instance that owns the entry.</param>
        internal string Read(PluginSettings settings) =>
            Convert.ToString(_value.GetValue(_entry.GetValue(settings, null), null), CultureInfo.InvariantCulture);
    }

    // The dump names predate PluginSettings, when five entries were private `_camelCase` Plugin fields; output stays byte-identical.
    private static string DumpName(PropertyInfo property) => property.Name switch
    {
        nameof(PluginSettings.EnableHiZCulling) => "hiZSetting",
        nameof(PluginSettings.KeepAllResearchGeometryVisible) => "debugSetting",
        nameof(PluginSettings.Overlay) => "overlaySetting",
        nameof(PluginSettings.OverlayCorner) => "overlayCorner",
        nameof(PluginSettings.OverlayScale) => "overlayScale",
        var name => name,
    };

    private static DumpedSetting[] _entries;

    /// <summary>Every <c>ConfigEntry&lt;T&gt;</c> property of <see cref="PluginSettings"/>, ordered by dump name (ordinal) so output is stable. Built once on first use.</summary>
    internal static DumpedSetting[] Entries => _entries ??= Build();

    private static DumpedSetting[] Build()
    {
        var properties = typeof(PluginSettings).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(properties, (a, b) => string.CompareOrdinal(DumpName(a), DumpName(b)));
        var list = new List<DumpedSetting>(properties.Length);
        foreach (var property in properties)
        {
            if (!property.PropertyType.IsGenericType || property.PropertyType.GetGenericTypeDefinition() != typeof(ConfigEntry<>))
            {
                continue;
            }

            list.Add(new DumpedSetting(property, property.PropertyType.GetProperty("Value")));
        }

        return list.ToArray();
    }
}
