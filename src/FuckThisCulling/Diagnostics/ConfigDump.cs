using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;

namespace FuckThisCulling.Diagnostics;

// Live ConfigEntry values of PluginSettings for provenance text and the census config hash.
// Reflection runs once; per-capture reads only call the cached PropertyInfo.
internal static class ConfigDump
{
    internal readonly struct Entry
    {
        private readonly PropertyInfo _entry;
        private readonly PropertyInfo _value;

        internal Entry(PropertyInfo entry, PropertyInfo value)
        {
            _entry = entry;
            _value = value;
        }

        // Dump names (config.<name>= lines, census filter) are persisted provenance; see DumpName.
        internal string Name => DumpName(_entry);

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

    private static Entry[] _entries;

    // Every ConfigEntry<> property of PluginSettings, ordered by dump name (ordinal) so output is stable.
    internal static Entry[] Entries => _entries ??= Build();

    private static Entry[] Build()
    {
        var properties = typeof(PluginSettings).GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(properties, (a, b) => string.CompareOrdinal(DumpName(a), DumpName(b)));
        var list = new List<Entry>(properties.Length);
        foreach (var property in properties)
        {
            if (!property.PropertyType.IsGenericType || property.PropertyType.GetGenericTypeDefinition() != typeof(ConfigEntry<>))
            {
                continue;
            }

            list.Add(new Entry(property, property.PropertyType.GetProperty("Value")));
        }

        return list.ToArray();
    }
}
