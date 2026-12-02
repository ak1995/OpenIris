//-----------------------------------------------------------------------
// <copyright file="Aravis.cs">
//     Licensed under the GNU Affero General Public License v3.0. See LICENSE in the repository root.
// </copyright>
//-----------------------------------------------------------------------
namespace OpenIris.Aravis
{
#nullable enable

    using System;
    using System.Runtime.InteropServices;

    /// <summary>
    /// The few functions of Aravis's C API (libaravis-0.8) that the camera needs. Every call that can fail
    /// takes a GError**, turned here into an AravisException.
    /// </summary>
    internal static class Native
    {
        private const string Arv = "libaravis-0.8.so.0";
        private const string GObject = "libgobject-2.0.so.0";
        private const string GLib = "libglib-2.0.so.0";

        // Device list
        [DllImport(Arv)] public static extern void arv_update_device_list();
        [DllImport(Arv)] public static extern uint arv_get_n_devices();
        [DllImport(Arv)] public static extern IntPtr arv_get_device_id(uint index);
        [DllImport(Arv)] public static extern IntPtr arv_get_device_vendor(uint index);
        [DllImport(Arv)] public static extern IntPtr arv_get_device_model(uint index);
        [DllImport(Arv)] public static extern IntPtr arv_get_device_serial_nbr(uint index);

        // Camera
        [DllImport(Arv)] public static extern IntPtr arv_camera_new([MarshalAs(UnmanagedType.LPUTF8Str)] string name, out IntPtr error);
        [DllImport(Arv)] public static extern IntPtr arv_camera_get_device(IntPtr camera);
        [DllImport(Arv)] public static extern IntPtr arv_camera_create_stream(IntPtr camera, IntPtr callback, IntPtr userData, out IntPtr error);
        [DllImport(Arv)] public static extern uint arv_camera_get_payload(IntPtr camera, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_camera_start_acquisition(IntPtr camera, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_camera_stop_acquisition(IntPtr camera, out IntPtr error);

        // Device features (GenICam)
        [DllImport(Arv)] [return: MarshalAs(UnmanagedType.I4)]
        public static extern int arv_device_is_feature_available(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_device_execute_command(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_device_set_boolean_feature_value(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, int value, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_device_set_string_feature_value(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, out IntPtr error);
        [DllImport(Arv)] public static extern IntPtr arv_device_get_string_feature_value(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_device_set_integer_feature_value(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, long value, out IntPtr error);
        [DllImport(Arv)] public static extern long arv_device_get_integer_feature_value(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_device_get_integer_feature_bounds(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, out long min, out long max, out IntPtr error);
        [DllImport(Arv)] public static extern long arv_device_get_integer_feature_increment(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_device_set_float_feature_value(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, double value, out IntPtr error);
        [DllImport(Arv)] public static extern double arv_device_get_float_feature_value(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, out IntPtr error);
        [DllImport(Arv)] public static extern void arv_device_get_float_feature_bounds(IntPtr device, [MarshalAs(UnmanagedType.LPUTF8Str)] string feature, out double min, out double max, out IntPtr error);

        // Stream and buffers
        [DllImport(Arv)] public static extern IntPtr arv_buffer_new_allocate(UIntPtr size);
        [DllImport(Arv)] public static extern void arv_stream_push_buffer(IntPtr stream, IntPtr buffer);
        [DllImport(Arv)] public static extern IntPtr arv_stream_timeout_pop_buffer(IntPtr stream, ulong timeoutMicroseconds);
        [DllImport(Arv)] public static extern IntPtr arv_stream_try_pop_buffer(IntPtr stream);
        [DllImport(Arv)] public static extern int arv_buffer_get_status(IntPtr buffer);
        [DllImport(Arv)] public static extern IntPtr arv_buffer_get_image_data(IntPtr buffer, out UIntPtr size);
        [DllImport(Arv)] public static extern int arv_buffer_get_image_width(IntPtr buffer);
        [DllImport(Arv)] public static extern int arv_buffer_get_image_height(IntPtr buffer);
        [DllImport(Arv)] public static extern int arv_buffer_get_image_x(IntPtr buffer);
        [DllImport(Arv)] public static extern int arv_buffer_get_image_y(IntPtr buffer);
        [DllImport(Arv)] public static extern ulong arv_buffer_get_timestamp(IntPtr buffer);
        [DllImport(Arv)] public static extern ulong arv_buffer_get_system_timestamp(IntPtr buffer);
        [DllImport(Arv)] public static extern ulong arv_buffer_get_frame_id(IntPtr buffer);

        // GObject / GLib
        [DllImport(GObject)] public static extern void g_object_unref(IntPtr obj);
        [DllImport(GLib)] public static extern void g_error_free(IntPtr error);

        /// <summary>ARV_BUFFER_STATUS_SUCCESS.</summary>
        public const int BufferStatusSuccess = 0;

        public static string? Str(IntPtr p) => p == IntPtr.Zero ? null : Marshal.PtrToStringUTF8(p);

        /// <summary>
        /// Throws if a call set its GError. GError is { GQuark domain; gint code; gchar *message; }.
        /// </summary>
        public static void Check(IntPtr error, string what)
        {
            if (error == IntPtr.Zero) return;
            var message = Marshal.PtrToStringUTF8(Marshal.ReadIntPtr(error, 8)) ?? "unknown error";
            g_error_free(error);
            throw new AravisException($"{what}: {message}");
        }
    }

    public class AravisException : Exception
    {
        public AravisException(string message) : base(message) { }
    }

    /// <summary>
    /// GenICam features of one device, by name, with Aravis errors as exceptions.
    /// </summary>
    internal sealed class Features
    {
        private readonly IntPtr device;

        public Features(IntPtr device) { this.device = device; }

        public bool IsAvailable(string name)
        {
            var available = Native.arv_device_is_feature_available(device, name, out var e) != 0;
            if (e != IntPtr.Zero) { Native.g_error_free(e); return false; }
            return available;
        }

        public void Execute(string name) { Native.arv_device_execute_command(device, name, out var e); Native.Check(e, name); }
        public void Set(string name, bool value) { Native.arv_device_set_boolean_feature_value(device, name, value ? 1 : 0, out var e); Native.Check(e, name); }
        public void Set(string name, string value) { Native.arv_device_set_string_feature_value(device, name, value, out var e); Native.Check(e, $"{name} = {value}"); }
        public void Set(string name, long value) { Native.arv_device_set_integer_feature_value(device, name, value, out var e); Native.Check(e, $"{name} = {value}"); }
        public void Set(string name, double value) { Native.arv_device_set_float_feature_value(device, name, value, out var e); Native.Check(e, $"{name} = {value}"); }
        public string GetString(string name) { var v = Native.arv_device_get_string_feature_value(device, name, out var e); Native.Check(e, name); return Native.Str(v) ?? string.Empty; }
        public long GetInteger(string name) { var v = Native.arv_device_get_integer_feature_value(device, name, out var e); Native.Check(e, name); return v; }
        public double GetFloat(string name) { var v = Native.arv_device_get_float_feature_value(device, name, out var e); Native.Check(e, name); return v; }
        public (long min, long max) IntegerBounds(string name) { Native.arv_device_get_integer_feature_bounds(device, name, out var min, out var max, out var e); Native.Check(e, name); return (min, max); }
        public long Increment(string name) { var v = Native.arv_device_get_integer_feature_increment(device, name, out var e); Native.Check(e, name); return Math.Max(1, v); }
        public (double min, double max) FloatBounds(string name) { Native.arv_device_get_float_feature_bounds(device, name, out var min, out var max, out var e); Native.Check(e, name); return (min, max); }

        /// <summary>Sets a feature the camera may not have; returns false (and why) instead of throwing.</summary>
        public bool TrySet(string name, string value, out string? why)
        {
            try { Set(name, value); why = null; return true; }
            catch (AravisException ex) { why = ex.Message; return false; }
        }
    }
}
