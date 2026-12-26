using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Wisp
{
    /// <summary>
    /// Compiles the code of a screen before it opens. .NET turns each method into machine code at its first call, and
    /// for a whole screen that is several frames at once: the first opening stumbled. Nothing is run and nothing is
    /// written to the disk; a method that cannot be prepared is simply compiled when it is called.
    /// </summary>
    static class Ahead
    {
        public static void Compile(params Type[] types)
        {
            new Thread(() => { foreach (var t in types) Compile(t); })
            { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "compile ahead" }.Start();
        }

        static void Compile(Type type)
        {
            const BindingFlags Own = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            if (type.ContainsGenericParameters || type.IsInterface) return;
            foreach (var m in type.GetMethods(Own)) Compile(m);
            foreach (var c in type.GetConstructors(Own)) if (!c.IsStatic) Compile(c);
            // The lambdas live in classes of their own inside it.
            foreach (var n in type.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)) Compile(n);
        }

        static void Compile(MethodBase m)
        {
            if (m.IsAbstract || m.ContainsGenericParameters || (m.Attributes & MethodAttributes.PinvokeImpl) != 0 || m.GetMethodBody() == null) return;
            try { RuntimeHelpers.PrepareMethod(m.MethodHandle); }
            catch { }
        }
    }
}
