using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

/// Sees whether any process with a given name is actually producing sound on the default output.
static class AudioActivity
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumeratorComObject { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, int mask, out IntPtr collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, int flags, out IntPtr session);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, int flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator enumerator);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.Interface)] out IAudioSessionControl2 session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr name);
        [PreserveSig] int SetDisplayName(IntPtr name, ref Guid eventContext);
        [PreserveSig] int GetIconPath(out IntPtr path);
        [PreserveSig] int SetIconPath(IntPtr path, ref Guid eventContext);
        [PreserveSig] int GetGroupingParam(out Guid groupingParam);
        [PreserveSig] int SetGroupingParam(ref Guid groupingParam, ref Guid eventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr notify);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr notify);
        [PreserveSig] int GetSessionIdentifier(out IntPtr id);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr id);
        [PreserveSig] int GetProcessId(out uint pid);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float peak);
    }

    public static string Dump()
    {
        var sb = new StringBuilder();
        IMMDeviceEnumerator enumerator = null; IMMDevice device = null; IAudioSessionManager2 manager = null; IAudioSessionEnumerator sessions = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            int hr0 = enumerator.GetDefaultAudioEndpoint(0, 0, out device); sb.Append("device=" + hr0 + " ");
            if (hr0 != 0 || device == null) return sb.ToString();
            Guid iid = typeof(IAudioSessionManager2).GUID;
            int hr1 = device.Activate(ref iid, 23, IntPtr.Zero, out object activated); sb.Append("activate=" + hr1 + " ");
            if (hr1 != 0 || activated == null) return sb.ToString();
            manager = (IAudioSessionManager2)activated;
            int hr2 = manager.GetSessionEnumerator(out sessions); sb.Append("enum=" + hr2 + " ");
            if (hr2 != 0 || sessions == null) return sb.ToString();
            int hr3 = sessions.GetCount(out int count); sb.Append("count=" + count + " (" + hr3 + ") ");
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl2 session = null;
                try
                {
                    int hg = sessions.GetSession(i, out session);
                    if (hg != 0 || session == null) { sb.Append("[" + i + " get=" + hg + "]"); continue; }
                    int hp = session.GetProcessId(out uint pid);
                    float peak = -1; int hm = -1;
                    var meter = session as IAudioMeterInformation;
                    if (meter != null) hm = meter.GetPeakValue(out peak);
                    sb.Append("[" + pid + ":" + peak.ToString("0.000") + " p=" + hp + " m=" + hm + "]");
                }
                catch (Exception e) { sb.Append("[ex:" + e.GetType().Name + "]"); }
                finally { if (session != null) try { Marshal.ReleaseComObject(session); } catch { } }
            }
        }
        catch (Exception e) { sb.Append(" ERR:" + e); }
        finally
        {
            if (sessions != null) try { Marshal.ReleaseComObject(sessions); } catch { }
            if (manager != null) try { Marshal.ReleaseComObject(manager); } catch { }
            if (device != null) try { Marshal.ReleaseComObject(device); } catch { }
            if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
        return sb.ToString();
    }

    public static bool IsProcessPlaying(string processName)
    {
        if (string.IsNullOrEmpty(processName)) return false;
        var pids = new HashSet<uint>();
        try
        {
            foreach (var p in Process.GetProcessesByName(processName)) { pids.Add((uint)p.Id); p.Dispose(); }
        }
        catch { }
        if (pids.Count == 0) return false;

        IMMDeviceEnumerator enumerator = null; IMMDevice device = null; IAudioSessionManager2 manager = null; IAudioSessionEnumerator sessions = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null) return false;
            Guid iid = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iid, 23, IntPtr.Zero, out object activated) != 0 || activated == null) return false;
            manager = (IAudioSessionManager2)activated;
            if (manager.GetSessionEnumerator(out sessions) != 0 || sessions == null) return false;
            if (sessions.GetCount(out int count) != 0) return false;
            for (int i = 0; i < count; i++)
            {
                IAudioSessionControl2 session = null;
                try
                {
                    if (sessions.GetSession(i, out session) != 0 || session == null) continue;
                    if (session.GetProcessId(out uint pid) != 0 || !pids.Contains(pid)) continue;
                    IAudioMeterInformation meter = session as IAudioMeterInformation;
                    if (meter == null) continue;
                    if (meter.GetPeakValue(out float peak) == 0 && peak > 0.002f) return true;
                }
                catch { }
                finally { if (session != null) try { Marshal.ReleaseComObject(session); } catch { } }
            }
        }
        catch { }
        finally
        {
            if (sessions != null) try { Marshal.ReleaseComObject(sessions); } catch { }
            if (manager != null) try { Marshal.ReleaseComObject(manager); } catch { }
            if (device != null) try { Marshal.ReleaseComObject(device); } catch { }
            if (enumerator != null) try { Marshal.ReleaseComObject(enumerator); } catch { }
        }
        return false;
    }
}
