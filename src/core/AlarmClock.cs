using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace KerK
{
    using Obj = Dictionary<string, object>;

    /// <summary>
    /// The alarms of the Kerbal Alarm Clock mod, when it is installed. It is reached
    /// by reflection, so this mod neither needs it to compile nor to run.
    /// </summary>
    public static class AlarmClock
    {
        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic |
                                 BindingFlags.Instance | BindingFlags.Static;

        static bool searched;
        static Type kac;        // KerbalAlarmClock.KerbalAlarmClock
        static Type alarmType;  // KerbalAlarmClock.KACAlarm

        static bool Find()
        {
            if (searched) return kac != null;
            searched = true;
            foreach (AssemblyLoader.LoadedAssembly a in AssemblyLoader.loadedAssemblies)
            {
                Type t = a.assembly.GetType("KerbalAlarmClock.KerbalAlarmClock", false);
                if (t == null) continue;
                alarmType = a.assembly.GetType("KerbalAlarmClock.KACAlarm", false);
                if (alarmType != null && t.GetField("alarms", Any) != null &&
                    t.GetField("APIInstance", Any) != null)
                    kac = t;
                break;
            }
            return kac != null;
        }

        static IList Alarms()
        {
            return kac.GetField("alarms", Any).GetValue(null) as IList;
        }

        static object Field(object alarm, string name)
        {
            FieldInfo f = alarmType.GetField(name, Any);
            return f != null ? f.GetValue(alarm) : null;
        }

        static double TimeOf(object alarm)
        {
            PropertyInfo p = alarmType.GetProperty("AlarmTimeUT", Any);
            return p != null ? Convert.ToDouble(p.GetValue(alarm, null)) : double.NaN;
        }

        /// <summary>
        /// Telemetry: the alarms of the game's own alarm clock and of the mod, by
        /// time. "available" says that there is at least one of the two here.
        /// </summary>
        public static object Info()
        {
            bool mod = Find();
            AlarmClockScenario stock = AlarmClockScenario.Instance;
            var d = new Obj { { "available", mod || stock != null }, { "mod", mod } };
            var list = new List<Obj>();
            IList alarms = mod ? Alarms() : null;
            if (alarms != null)
            {
                foreach (object alarm in alarms)
                {
                    if (alarm == null) continue;
                    string vesselId = Field(alarm, "VesselID") as string ?? "";
                    var item = new Obj
                    {
                        { "id", Field(alarm, "ID") as string },
                        { "source", "Kerbal Alarm Clock" },
                        { "name", Field(alarm, "Name") as string },
                        { "notes", Field(alarm, "Notes") as string },
                        { "kind", Convert.ToString(Field(alarm, "TypeOfAlarm")) },
                        { "ut", TimeOf(alarm) },
                        { "triggered", Field(alarm, "Triggered") as bool? ?? false },
                    };
                    if (vesselId != "")
                    {
                        foreach (Vessel v in FlightGlobals.Vessels)
                        {
                            if (v == null || v.id.ToString() != vesselId) continue;
                            AddVessel(item, v);
                            break;
                        }
                    }
                    list.Add(item);
                }
            }
            if (stock != null && stock.alarms != null)
            {
                foreach (AlarmTypeBase alarm in stock.alarms.Values)
                {
                    if (alarm == null) continue;
                    var item = new Obj
                    {
                        { "id", "stock:" + alarm.Id },
                        { "source", "Stock alarm clock" },
                        { "name", alarm.title },
                        { "notes", alarm.description },
                        { "kind", alarm.TypeName },
                        { "ut", alarm.ut },
                        { "triggered", alarm.Triggered },
                    };
                    if (alarm.vesselId != 0)
                    {
                        foreach (Vessel v in FlightGlobals.Vessels)
                        {
                            if (v == null || v.persistentId != alarm.vesselId) continue;
                            AddVessel(item, v);
                            break;
                        }
                    }
                    list.Add(item);
                }
            }
            list.Sort((a, b) => ((double)a["ut"]).CompareTo((double)b["ut"]));
            d["list"] = list;
            return d;
        }

        static void AddVessel(Obj item, Vessel v)
        {
            item["vesselId"] = v.id.ToString();
            item["vessel"] = v.vesselName;
            item["active"] = v == FlightGlobals.ActiveVessel;
        }

        static object Api()
        {
            if (!Find()) throw new CommandException("Kerbal Alarm Clock is not installed");
            object api = kac.GetField("APIInstance", Any).GetValue(null);
            if (api == null) throw new CommandException("Kerbal Alarm Clock is not running here");
            return api;
        }

        /// <summary>alarm.add {name, ut, margin?, notes?, vessel?, action?}</summary>
        public static object Add(Args a)
        {
            object api = Api();
            double ut = a.Double("ut");
            if (double.IsNaN(ut) || ut <= Planetarium.GetUniversalTime())
                throw new CommandException("That time has already passed");
            string name = a.String("name");
            if (string.IsNullOrEmpty(name)) name = "Alarm";

            MethodInfo create = kac.GetMethod("CreateAlarm", Any);
            Type kinds = alarmType.GetNestedType("AlarmTypeEnum", Any);
            if (create == null || kinds == null)
                throw new CommandException("This Kerbal Alarm Clock version is not supported");
            // A plain time alarm: the other kinds expect data only the mod itself fills in.
            var id = create.Invoke(api, new[] { Enum.Parse(kinds, "Raw"), name, ut }) as string;

            object alarm = null;
            foreach (object x in Alarms())
                if (x != null && (Field(x, "ID") as string) == id) alarm = x;
            if (alarm == null) return id;

            Set(alarm, "Notes", a.Has("notes") ? a.String("notes") : "");
            Set(alarm, "AlarmMarginSecs", a.Has("margin") ? a.Double("margin") : 0.0);
            if (a.Has("vessel") && a.Bool("vessel") && HighLogic.LoadedSceneIsFlight &&
                FlightGlobals.ActiveVessel != null)
                Set(alarm, "VesselID", FlightGlobals.ActiveVessel.id.ToString());
            SetAction(alarm, a.Has("action") ? a.String("action") : "kill");
            return id;
        }

        static void Set(object target, string name, object value)
        {
            FieldInfo f = target.GetType().GetField(name, Any);
            if (f != null) f.SetValue(target, value);
        }

        // What happens when the alarm goes off: "kill" stops time warp, "pause"
        // pauses the game, "message" only shows the message.
        static void SetAction(object alarm, string action)
        {
            FieldInfo field = alarmType.GetField("Actions", Any);
            if (field == null) return;
            object actions = field.GetValue(alarm);
            if (actions == null)
            {
                actions = Activator.CreateInstance(field.FieldType);
                field.SetValue(alarm, actions);
            }
            FieldInfo warp = field.FieldType.GetField("Warp", Any);
            FieldInfo message = field.FieldType.GetField("Message", Any);
            if (warp != null)
                warp.SetValue(actions, Enum.Parse(warp.FieldType,
                    action == "pause" ? "PauseGame" : action == "message" ? "DoNothing" : "KillWarp"));
            if (message != null) message.SetValue(actions, Enum.Parse(message.FieldType, "Yes"));
            Set(actions, "PlaySound", true);
            Set(actions, "DeleteWhenDone", false);
        }

        /// <summary>alarm.remove {id}</summary>
        public static object Remove(Args a)
        {
            object api = Api();
            MethodInfo delete = kac.GetMethod("DeleteAlarm", Any);
            if (delete == null)
                throw new CommandException("This Kerbal Alarm Clock version is not supported");
            if (!(delete.Invoke(api, new object[] { a.String("id") }) as bool? ?? false))
                throw new CommandException("That alarm no longer exists");
            return null;
        }
    }
}
