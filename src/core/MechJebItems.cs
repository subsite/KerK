using System;
using System.Collections.Generic;
using System.Reflection;
using KSP.Localization;
using MuMech;

namespace KSPDashboard
{
    using Obj = Dictionary<string, object>;

    /// <summary>
    /// MechJeb's info items: every value readout that can be put in one of its custom
    /// info windows. They are listed and read generically, so the panel can show any
    /// of them without a backend change. Only the items some panel is watching are
    /// computed.
    /// </summary>
    public static partial class MechJebBridge
    {
        // A value item keeps its getter and formatter private. They are used directly,
        // because the public UpdateItem() also switches the item to "refreshed from
        // outside", which would freeze it in MechJeb's own windows.
        static readonly FieldInfo GetValueField = typeof(ValueInfoItem).GetField("getValue", Private);
        static readonly FieldInfo ObjectField = typeof(ValueInfoItem).GetField("_obj", Private);
        static readonly MethodInfo FormatMethod =
            typeof(ValueInfoItem).GetMethod("GetStringValue", Private);

        static readonly Dictionary<WsClient, HashSet<string>> Watchers =
            new Dictionary<WsClient, HashSet<string>>();

        // Items belong to one MechJeb instance, so the lookup is rebuilt per vessel.
        static MechJebCore itemsCore;
        static List<ValueInfoItem> itemList;
        static Dictionary<string, ValueInfoItem> itemsById;

        static bool LoadItems(MechJebCore core)
        {
            if (core == itemsCore && itemList != null) return true;
            itemsCore = null;
            itemList = null;
            itemsById = null;
            if (GetValueField == null || ObjectField == null || FormatMethod == null) return false;

            var editor = core.GetComputerModule<MechJebModuleCustomWindowEditor>();
            if (editor == null || editor.registry == null || editor.registry.Count == 0)
                return false; // not registered yet; try again on the next call

            var list = new List<ValueInfoItem>();
            var byId = new Dictionary<string, ValueInfoItem>();
            foreach (InfoItem item in editor.registry)
            {
                var value = item as ValueInfoItem;
                if (value == null || !value.showInFlight || string.IsNullOrEmpty(value.id) ||
                    byId.ContainsKey(value.id))
                    continue;
                list.Add(value);
                byId[value.id] = value;
            }
            itemsCore = core;
            itemList = list;
            itemsById = byId;
            return true;
        }

        static object ListItems(MechJebCore core)
        {
            if (!LoadItems(core)) throw new CommandException("MechJeb readouts are not ready yet");
            var list = new List<object>();
            foreach (ValueInfoItem item in itemList)
            {
                list.Add(new Obj
                {
                    { "id", item.id },
                    { "name", string.IsNullOrEmpty(item.localizedName) ? item.name : item.localizedName },
                    { "category", item.category.ToString() },
                    { "description", item.description },
                });
            }
            return list;
        }

        /// <summary>Replaces the set of items one panel wants to receive.</summary>
        static object Watch(WsClient client, Args a)
        {
            var ids = new HashSet<string>();
            var list = a.List("ids");
            if (list != null)
                foreach (object id in list)
                    if (id is string && ids.Count < 500) ids.Add((string)id);
            if (ids.Count > 0) Watchers[client] = ids;
            else Watchers.Remove(client);
            return null;
        }

        /// <summary>Current values of all watched items, or null when nobody watches.</summary>
        public static object ItemValues(Vessel v)
        {
            if (Watchers.Count == 0) return null;

            List<WsClient> gone = null;
            var wanted = new HashSet<string>();
            foreach (var kv in Watchers)
            {
                if (kv.Key.Closed) (gone ?? (gone = new List<WsClient>())).Add(kv.Key);
                else wanted.UnionWith(kv.Value);
            }
            if (gone != null)
                foreach (WsClient c in gone) Watchers.Remove(c);
            if (wanted.Count == 0) return null;

            MechJebCore core = Core(v);
            if (core == null || !LoadItems(core)) return null;

            var values = new Obj();
            foreach (string id in wanted)
            {
                ValueInfoItem item;
                if (!itemsById.TryGetValue(id, out item)) continue;
                var entry = new Obj();
                try
                {
                    var getter = (Func<object, object>)GetValueField.GetValue(item);
                    object raw = getter(ObjectField.GetValue(item));
                    string text = (string)FormatMethod.Invoke(item, new[] { raw });
                    entry["t"] = Localizer.Format(text).Trim();
                    if (raw is double) entry["v"] = (double)raw;
                    else if (raw is float) entry["v"] = (double)(float)raw;
                    else if (raw is int) entry["v"] = (int)raw;
                }
                catch (Exception)
                {
                    entry["t"] = null;
                }
                values[id] = entry;
            }
            return values;
        }
    }
}
