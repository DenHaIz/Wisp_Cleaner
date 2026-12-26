using System;
using System.Runtime.InteropServices;

namespace Wisp
{
    /// <summary>Calls to COM objects that have no interface declared: by the place of a method in the object's table.</summary>
    static class Dxgi
    {
        public static T Method<T>(IntPtr com, int slot) where T : class
        {
            IntPtr f = Marshal.ReadIntPtr(Marshal.ReadIntPtr(com), slot * IntPtr.Size);
            return (T)(object)Marshal.GetDelegateForFunctionPointer(f, typeof(T));
        }
    }
}
