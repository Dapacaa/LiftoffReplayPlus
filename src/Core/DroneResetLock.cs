using System;
using System.Reflection;

namespace LiftoffGhostLines
{
    // FlightManager's drone-reset lock, across game versions:
    //   1.x: void LockDroneReset(object owner) / void UnlockDroneReset(object owner)
    //   2.0: <claim> LockDroneReset(object owner), released by disposing the claim.
    // The 2.0 claim type lives in Liftoff.Claims under an obfuscated name that can
    // change with every game build, so the method is bound by reflection and the
    // result held as a plain IDisposable. A direct call would bake that return type
    // into our IL and fail to JIT (MissingMethodException) after the next rename.
    internal static class DroneResetLock
    {
        private static bool resolved;
        private static MethodInfo lockMethod;
        private static MethodInfo unlockMethod;

        private sealed class LegacyRelease : IDisposable
        {
            private FlightManager fm;
            private readonly object owner;
            public LegacyRelease(FlightManager fm, object owner) { this.fm = fm; this.owner = owner; }
            public void Dispose()
            {
                FlightManager target = fm;
                fm = null;
                if (target == null || unlockMethod == null)
                    return;
                unlockMethod.Invoke(target, new object[] { owner });
            }
        }

        private static void Resolve()
        {
            if (resolved)
                return;
            resolved = true;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type fmType = typeof(FlightManager);
            lockMethod = FindOneObjectParam(fmType, "LockDroneReset", flags);
            unlockMethod = FindOneObjectParam(fmType, "UnlockDroneReset", flags);
            if (lockMethod == null)
                ModLog.LogWarning("[GhostLines] FlightManager.LockDroneReset not found; replay/freecam drone hold uses the reset gate only");
        }

        private static MethodInfo FindOneObjectParam(Type t, string name, BindingFlags flags)
        {
            MethodInfo[] methods = t.GetMethods(flags);
            for (int i = 0; i < methods.Length; i++)
            {
                if (methods[i].Name != name)
                    continue;
                ParameterInfo[] ps = methods[i].GetParameters();
                if (ps.Length == 1 && ps[0].ParameterType == typeof(object))
                    return methods[i];
            }
            return null;
        }

        // Takes the lock for owner. Returns the handle that releases it, or null
        // when the lock API is missing. Exceptions from the game propagate.
        internal static IDisposable Acquire(FlightManager fm, object owner)
        {
            Resolve();
            if (fm == null || lockMethod == null)
                return null;
            object result;
            try { result = lockMethod.Invoke(fm, new object[] { owner }); }
            catch (TargetInvocationException tie) when (tie.InnerException != null)
            {
                throw tie.InnerException;
            }
            IDisposable claim = result as IDisposable;
            if (claim != null)
                return claim;
            if (unlockMethod != null)
                return new LegacyRelease(fm, owner);
            return null;
        }
    }
}
