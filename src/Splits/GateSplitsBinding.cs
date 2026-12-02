using System;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using System.Collections.Generic;
using HarmonyLib;
using Debug = LiftoffGhostLines.ModLog;
using static LiftoffGhostLines.GhostLinesPlugin;
using static LiftoffGhostLines.Prefs;

namespace LiftoffGhostLines
{
    // Event-driven gate capture. Liftoff's race participant interface declares a
    // per-gate event (participant, RaceCheckpointPassage, float) and owns a lap
    // timer backed by an ObscuredFloat. The participant types are name-obfuscated
    // and change between builds, so every member is located by shape rather than
    // by name. Written independently from the game's structure; no third-party
    // code is reproduced.
    internal static class GateSplitsBinding
    {
        public static bool Resolved { get; private set; }
        public static bool Subscribed { get { return gateHandler != null && IsAlive(activePlayer); } }
        public static System.Reflection.PropertyInfo HudPlayerProperty { get; private set; }

        private static object activePlayer;
        // The race HUD that last assigned the player; when it is destroyed the
        // race is over and the subscription is stale.
        private static object activeHud;

        // Unity-null aware: a destroyed participant/HUD compares equal to null
        // only through UnityEngine.Object's operator.
        private static bool IsAlive(object o)
        {
            if (o == null)
                return false;
            UnityEngine.Object uo = o as UnityEngine.Object;
            return (object)uo == null || uo != null;
        }

        public static void SetHud(object hud)
        {
            activeHud = hud;
        }

        // Called on scene change: drop the subscription if the player or the HUD
        // that owned it is gone, so the trigger fallback takes over again.
        public static void DetachIfStale()
        {
            if (gateHandler == null && activePlayer == null)
                return;
            if (!IsAlive(activePlayer) || (activeHud != null && !IsAlive(activeHud)))
                Detach();
        }
        private static Delegate gateHandler;
        private static System.Type participantType;
        private static System.Reflection.EventInfo gateEvent;
        private static System.Reflection.PropertyInfo raceAccessorProperty;
        private static System.Reflection.PropertyInfo raceMemberProperty;
        private static System.Reflection.PropertyInfo raceNameProperty;
        private static System.Reflection.PropertyInfo raceIdProperty;
        private static System.Reflection.FieldInfo raceIdStrField;
        private static System.Type raceType;

        public static bool Resolve()
        {
            if (Resolved)
                return true;
            try
            {
                System.Type passageType = typeof(RaceCheckpointPassage);
                System.Type[] types = GameAccess.GameTypes();

                if (!FindGateEvent(types, passageType, out participantType, out gateEvent))
                    return false;
                if (!FindLapTimer())
                    return false;
                if (!FindHudProperty(types))
                    return false;
                FindRaceIdentity();
                BuildLapTimeAccessor();
                Resolved = true;
                if (ModLog.DebugEnabled) GhostLinesPlugin.LogGateSplitsMessage("[GhostLines] gate-splits event binding resolved" +
                    (raceType != null ? " (race identity available)" : " (no race identity)"));
                return true;
            }
            catch (System.Exception ex)
            {
                ModLog.LogWarning("[GhostLines] gate-splits binding failed: " + ex.Message);
                return false;
            }
        }

        // The participant interface is the only interface whose event handler is
        // Action<itself, RaceCheckpointPassage, float>.
        private static bool FindGateEvent(System.Type[] types, System.Type passageType,
            out System.Type participant, out System.Reflection.EventInfo found)
        {
            participant = null;
            found = null;
            for (int i = 0; i < types.Length; i++)
            {
                System.Type t = types[i];
                if (t == null || !t.IsInterface)
                    continue;
                System.Reflection.EventInfo[] events;
                try
                {
                    events = t.GetEvents(System.Reflection.BindingFlags.Public |
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly);
                }
                catch { continue; }
                for (int e = 0; e < events.Length; e++)
                {
                    System.Type handler;
                    try { handler = events[e].EventHandlerType; }
                    catch { continue; }
                    if (handler == null || !handler.IsGenericType ||
                        handler.GetGenericTypeDefinition() != typeof(System.Action<,,>))
                        continue;
                    System.Type[] args = handler.GetGenericArguments();
                    if (args[0] == t && args[1] == passageType && args[2] == typeof(float))
                    {
                        if (found != null)
                            return false; // ambiguous — unsupported build
                        found = events[e];
                        participant = t;
                    }
                }
            }
            return found != null;
        }

        // A participant timer: a property whose type exposes an ObscuredFloat (or,
        // failing that, a plain float) that converts to float.
        private sealed class TimerCandidate
        {
            public System.Reflection.PropertyInfo timer;
            public System.Reflection.PropertyInfo value;
            public System.Reflection.MethodInfo toFloat;
            public bool obscured;
            public System.Func<object, float> fast;
        }

        private static readonly List<TimerCandidate> lapTimers = new List<TimerCandidate>();

        // 1.x declared the lap timer on the participant interface itself. 2.0 moved
        // it to an inherited interface next to the race timer, both of the same
        // timer type (the lap timer is reset at every lap, the race timer is not).
        // Every candidate is kept and GetLapTime reads the smallest, since a lap
        // can never take longer than the race it is part of.
        private static bool FindLapTimer()
        {
            lapTimers.Clear();
            var owners = new List<System.Type> { participantType };
            try { owners.AddRange(participantType.GetInterfaces()); } catch { }
            for (int oi = 0; oi < owners.Count; oi++)
            {
                System.Reflection.PropertyInfo[] props;
                try
                {
                    props = owners[oi].GetProperties(
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.DeclaredOnly);
                }
                catch { continue; }
                for (int i = 0; i < props.Length; i++)
                {
                    TimerCandidate c = TryTimerCandidate(props[i]);
                    if (c != null)
                        lapTimers.Add(c);
                }
            }
            // A real timer is ObscuredFloat-backed; plain float properties on other
            // holder types (the drone, the race tracker) are only a last resort.
            bool anyObscured = false;
            for (int i = 0; i < lapTimers.Count; i++)
                anyObscured |= lapTimers[i].obscured;
            if (anyObscured)
                lapTimers.RemoveAll(c => !c.obscured);
            else if (lapTimers.Count > 1)
                lapTimers.RemoveRange(1, lapTimers.Count - 1);
            if (lapTimers.Count == 0)
                return false;
            if (ModLog.DebugEnabled) GhostLinesPlugin.LogGateSplitsMessage("[GhostLines] gate-splits timer candidates=" + lapTimers.Count);
            return true;
        }

        private static TimerCandidate TryTimerCandidate(System.Reflection.PropertyInfo p)
        {
            if (p == null || !p.CanRead || p.GetIndexParameters().Length != 0)
                return null;
            System.Type holder;
            try { holder = p.PropertyType; } catch { return null; }
            if (holder == null || holder.IsPrimitive || holder == typeof(string) || holder.IsInterface)
                return null;
            System.Reflection.PropertyInfo valueProp = null;
            System.Reflection.PropertyInfo floatFallback = null;
            try
            {
                System.Reflection.PropertyInfo[] inner = holder.GetProperties(
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                for (int k = 0; k < inner.Length; k++)
                {
                    if (!inner[k].CanRead || inner[k].GetIndexParameters().Length != 0)
                        continue;
                    System.Type it;
                    try { it = inner[k].PropertyType; } catch { continue; }
                    if (it == null)
                        continue;
                    if (it.Name == "ObscuredFloat")
                    {
                        valueProp = inner[k];
                        break;
                    }
                    if (it == typeof(float) && floatFallback == null)
                        floatFallback = inner[k];
                }
            }
            catch { return null; }
            bool obscured = valueProp != null;
            if (valueProp == null)
                valueProp = floatFallback;
            if (valueProp == null)
                return null;
            System.Reflection.MethodInfo toFloat = null;
            if (valueProp.PropertyType != typeof(float))
            {
                try
                {
                    System.Reflection.MethodInfo[] methods = valueProp.PropertyType.GetMethods(
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static);
                    for (int mi = 0; mi < methods.Length; mi++)
                    {
                        if ((methods[mi].Name == "op_Implicit" || methods[mi].Name == "op_Explicit") &&
                            methods[mi].ReturnType == typeof(float))
                        {
                            System.Reflection.ParameterInfo[] ps = methods[mi].GetParameters();
                            if (ps.Length == 1 && ps[0].ParameterType == valueProp.PropertyType)
                            {
                                toFloat = methods[mi];
                                break;
                            }
                        }
                    }
                }
                catch { }
                if (toFloat == null)
                    return null;
            }
            return new TimerCandidate { timer = p, value = valueProp, toFloat = toFloat, obscured = obscured };
        }

        // The local HUD owns a settable property of the participant type. Prefer a
        // candidate whose declaring type also holds a lap-timer UI field.
        private static bool FindHudProperty(System.Type[] types)
        {
            System.Reflection.PropertyInfo first = null;
            System.Reflection.PropertyInfo preferred = null;
            for (int i = 0; i < types.Length; i++)
            {
                System.Type t = types[i];
                if (t == null || t.IsInterface || t.IsAbstract)
                    continue;
                System.Reflection.PropertyInfo[] props;
                try
                {
                    props = t.GetProperties(System.Reflection.BindingFlags.Public |
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance |
                        System.Reflection.BindingFlags.DeclaredOnly);
                }
                catch { continue; }
                for (int p = 0; p < props.Length; p++)
                {
                    System.Type pt;
                    try { pt = props[p].PropertyType; } catch { continue; }
                    if (pt != participantType)
                        continue;
                    if (props[p].GetSetMethod(true) == null || props[p].GetGetMethod(true) == null)
                        continue;
                    if (first == null)
                        first = props[p];
                    if (preferred == null)
                    {
                        try
                        {
                            System.Reflection.FieldInfo[] fields = t.GetFields(
                                System.Reflection.BindingFlags.Public |
                                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                            for (int f = 0; f < fields.Length; f++)
                            {
                                if (fields[f].FieldType != null &&
                                    fields[f].FieldType.Name.IndexOf("LapTimer",
                                        System.StringComparison.OrdinalIgnoreCase) >= 0)
                                {
                                    preferred = props[p];
                                    break;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            HudPlayerProperty = preferred ?? first;
            return HudPlayerProperty != null;
        }

        // Race identity is optional; reference splits just reset if it is missing.
        private static void FindRaceIdentity()
        {
            try
            {
                System.Reflection.PropertyInfo[] props = participantType.GetProperties(
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance |
                    System.Reflection.BindingFlags.DeclaredOnly);
                for (int i = 0; i < props.Length; i++)
                {
                    if (IsTimerProperty(props[i]) || !props[i].CanRead)
                        continue;
                    System.Type holder = props[i].PropertyType;
                    if (holder == null || holder.IsPrimitive || holder == typeof(string))
                        continue;
                    System.Reflection.PropertyInfo[] inner;
                    try
                    {
                        inner = holder.GetProperties(System.Reflection.BindingFlags.Public |
                            System.Reflection.BindingFlags.Instance);
                    }
                    catch { continue; }
                    for (int k = 0; k < inner.Length; k++)
                    {
                        System.Type it;
                        try { it = inner[k].PropertyType; } catch { continue; }
                        if (it != null && it.Name == "Race" && inner[k].CanRead)
                        {
                            raceAccessorProperty = props[i];
                            raceMemberProperty = inner[k];
                            raceType = it;
                            break;
                        }
                    }
                    if (raceType != null)
                        break;
                }
                if (raceType == null)
                    return;
                raceNameProperty = raceType.GetProperty("Name",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                raceIdProperty = raceType.GetProperty("LocalID",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (raceIdProperty != null)
                    raceIdStrField = raceIdProperty.PropertyType.GetField("str",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
            }
            catch { }
        }

        public static void Attach(object player)
        {
            if (player == null)
            {
                Detach();
                return;
            }
            if (ReferenceEquals(player, activePlayer) && gateHandler != null)
                return;
            Detach();
            try
            {
                System.Reflection.MethodInfo dispatch = typeof(GateSplitsBinding).GetMethod(
                    "Dispatch", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
                var thunk = new System.Reflection.Emit.DynamicMethod(
                    "GhGateSplitsThunk", typeof(void),
                    new System.Type[] { participantType, typeof(RaceCheckpointPassage), typeof(float) },
                    typeof(GateSplitsBinding), true);
                System.Reflection.Emit.ILGenerator il = thunk.GetILGenerator();
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_2);
                il.Emit(System.Reflection.Emit.OpCodes.Call, dispatch);
                il.Emit(System.Reflection.Emit.OpCodes.Ret);
                gateHandler = thunk.CreateDelegate(gateEvent.EventHandlerType);
                gateEvent.AddEventHandler(player, gateHandler);
                activePlayer = player;
                if (ModLog.DebugEnabled) GhostLinesPlugin.LogGateSplitsMessage("[GhostLines] gate-splits subscribed to the game gate event");
            }
            catch (System.Exception ex)
            {
                gateHandler = null;
                activePlayer = null;
                ModLog.LogWarning("[GhostLines] gate-splits subscribe failed: " + ex.Message);
            }
        }

        public static void Detach()
        {
            if (activePlayer != null && gateHandler != null)
            {
                try { gateEvent.RemoveEventHandler(activePlayer, gateHandler); }
                catch { }
            }
            activePlayer = null;
            activeHud = null;
            gateHandler = null;
        }

        private static bool dispatchErrorLogged = false;

        private static void Dispatch(object player, object passage, float gameDelta)
        {
            try
            {
                GhostLinePoller p = GhostLinesPlugin.poller;
                if (p == null || passage == null)
                    return;
                string id = ((RaceCheckpointPassage)passage).passageId;
                float lapTime = GetLapTime(player);
                p.OnRaceGateEvent(id, lapTime);
            }
            catch (System.Exception ex)
            {
                if (!dispatchErrorLogged)
                {
                    dispatchErrorLogged = true;
                    ModLog.LogWarning("[GhostLines] gate-splits dispatch EX " + ex);
                }
            }
        }

        public static float CurrentLapTime()
        {
            return IsAlive(activePlayer) ? GetLapTime(activePlayer) : -1f;
        }

        private static bool IsTimerProperty(System.Reflection.PropertyInfo p)
        {
            for (int i = 0; i < lapTimers.Count; i++)
            {
                if (lapTimers[i].timer == p)
                    return true;
            }
            return false;
        }

        // Per-frame reflection (two PropertyInfo.GetValue calls plus a boxing
        // op_Implicit.Invoke) was the one recurring cost in the gate-splits tick.
        // The same chain is compiled to an IL delegate once per timer; a candidate
        // whose delegate build fails reads through reflection instead.
        private static void BuildLapTimeAccessor()
        {
            for (int i = 0; i < lapTimers.Count; i++)
                lapTimers[i].fast = BuildTimerReader(lapTimers[i]);
        }

        private static System.Func<object, float> BuildTimerReader(TimerCandidate c)
        {
            try
            {
                System.Type holder = c.timer.PropertyType;
                System.Type valueType = c.value.PropertyType;
                System.Reflection.MethodInfo getTimer = c.timer.GetGetMethod(true);
                System.Reflection.MethodInfo getTimerValue = c.value.GetGetMethod(true);
                if (getTimer == null || getTimerValue == null || holder.IsValueType)
                    return null;
                var thunk = new System.Reflection.Emit.DynamicMethod(
                    "GhLapTimeRead", typeof(float), new System.Type[] { typeof(object) },
                    typeof(GateSplitsBinding), true);
                System.Reflection.Emit.ILGenerator il = thunk.GetILGenerator();
                System.Reflection.Emit.Label notNull = il.DefineLabel();
                il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                il.Emit(System.Reflection.Emit.OpCodes.Callvirt, getTimer);
                // A timer that doesn't exist yet reads as -1 instead of throwing.
                il.Emit(System.Reflection.Emit.OpCodes.Dup);
                il.Emit(System.Reflection.Emit.OpCodes.Brtrue_S, notNull);
                il.Emit(System.Reflection.Emit.OpCodes.Pop);
                il.Emit(System.Reflection.Emit.OpCodes.Ldc_R4, -1f);
                il.Emit(System.Reflection.Emit.OpCodes.Ret);
                il.MarkLabel(notNull);
                il.Emit(System.Reflection.Emit.OpCodes.Callvirt, getTimerValue);
                if (valueType != typeof(float))
                    il.Emit(System.Reflection.Emit.OpCodes.Call, c.toFloat);
                il.Emit(System.Reflection.Emit.OpCodes.Ret);
                return (System.Func<object, float>)thunk.CreateDelegate(typeof(System.Func<object, float>));
            }
            catch
            {
                return null;
            }
        }

        private static float ReadTimer(TimerCandidate c, object player)
        {
            if (c.fast != null)
            {
                try { return c.fast(player); }
                catch { return -1f; }
            }
            try
            {
                object timer = c.timer.GetValue(player, null);
                if (timer == null)
                    return -1f;
                object raw = c.value.GetValue(timer, null);
                if (raw == null)
                    return -1f;
                if (raw is float)
                    return (float)raw;
                if (c.toFloat == null)
                    return -1f;
                return (float)c.toFloat.Invoke(null, new object[] { raw });
            }
            catch { return -1f; }
        }

        // The smallest running timer is the lap timer (see FindLapTimer).
        private static float GetLapTime(object player)
        {
            float best = -1f;
            for (int i = 0; i < lapTimers.Count; i++)
            {
                float v = ReadTimer(lapTimers[i], player);
                if (v >= 0f && (best < 0f || v < best))
                    best = v;
            }
            return best;
        }

        private static object CurrentRace()
        {
            if (!IsAlive(activePlayer) || raceAccessorProperty == null || raceMemberProperty == null)
                return null;
            try
            {
                object accessor = raceAccessorProperty.GetValue(activePlayer, null);
                return accessor == null ? null : raceMemberProperty.GetValue(accessor, null);
            }
            catch { return null; }
        }

        public static string CurrentRaceName()
        {
            object race = CurrentRace();
            if (race == null)
                return null;
            try
            {
                if (raceNameProperty != null)
                    return raceNameProperty.GetValue(race, null) as string;
            }
            catch { }
            return null;
        }

        public static string CurrentRaceKey()
        {
            object race = CurrentRace();
            if (race == null)
                return null;
            try
            {
                if (raceIdProperty != null && raceIdStrField != null)
                {
                    object id = raceIdProperty.GetValue(race, null);
                    string str = id == null ? null : raceIdStrField.GetValue(id) as string;
                    if (!string.IsNullOrEmpty(str))
                        return str;
                }
            }
            catch { }
            try
            {
                string name = CurrentRaceName();
                if (!string.IsNullOrEmpty(name))
                    return name;
            }
            catch { }
            return race.GetHashCode().ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
