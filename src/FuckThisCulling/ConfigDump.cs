using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using BepInEx.Configuration;

namespace FuckThisCulling;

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

        internal string Name => _field.Name;

        // null: the ConfigEntry field is not bound on this host (fixture-built or partially initialized).
        internal string Read(Plugin host)
        {
            var config = _field.GetValue(host);
            return config == null ? null : Convert.ToString(_value.GetValue(config, null), CultureInfo.InvariantCulture);
        }
    }

    private static Entry[] _entries;

    // Every ConfigEntry<> instance field of Plugin, ordered by field name (ordinal) so output is stable.
    internal static Entry[] Entries => _entries ??= Build();

    private static Entry[] Build()
    {
        var fields = typeof(Plugin).GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        Array.Sort(fields, (a, b) => string.CompareOrdinal(a.Name, b.Name));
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
