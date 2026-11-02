using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;

namespace FuckThisCulling.Diagnostics;

// Live ConfigEntry values of the Plugin host for provenance text and the census config hash.
// Reflection runs once; per-capture reads only call the cached FieldInfo/PropertyInfo.
internal static class ConfigDump
{
    internal readonly struct Entry
    {
        private readonly FieldInfo _field;
        private readonly PropertyInfo _value;

        internal Entry(FieldInfo field, PropertyInfo value)
        {
            _field = field;
            _value = value;
        }

        // Private fields are `_camelCase`; the dump names (config.<name>= lines, census filter) stay the bare name.
        internal string Name => DumpName(_field);

        // null: the ConfigEntry field is not bound on this host (fixture-built or partially initialized).
        internal string Read(Plugin host)
        {
            var config = _field.GetValue(host);
            return config == null ? null : Convert.ToString(_value.GetValue(config, null), CultureInfo.InvariantCulture);
        }
    }

    private static string DumpName(FieldInfo field) =>
        field.Name.StartsWith("_", StringComparison.Ordinal) ? field.Name.Substring(1) : field.Name;

    private static Entry[] _entries;

    // Every ConfigEntry<> instance field of Plugin, ordered by field name (ordinal) so output is stable.
    internal static Entry[] Entries => _entries ??= Build();

    private static Entry[] Build()
    {
        var fields = typeof(Plugin).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(fields, (a, b) => string.CompareOrdinal(DumpName(a), DumpName(b)));
        var list = new List<Entry>(fields.Length);
        foreach (var field in fields)
        {
            if (!field.FieldType.IsGenericType || field.FieldType.GetGenericTypeDefinition() != typeof(ConfigEntry<>))
            {
                continue;
            }

            list.Add(new Entry(field, field.FieldType.GetProperty("Value")));
        }

        return list.ToArray();
    }
}
