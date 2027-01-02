/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Native chat composer microphone button: opens Windows voice typing (Win+H) on the focused prompt box
 *          and tells whether it is listening right now
 *
 * *******************************************************************************************************************/

using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ClaudeCodeVS.UI
{
    /// <summary>
    /// Starts Windows' own voice typing (the Win+H panel) for whatever text box has keyboard focus.
    /// The CLI's push-to-talk voice mode lives in its interactive screen, which native mode never
    /// runs, so the composer relies on the OS dictation instead: no API key, no audio leaves the
    /// machine through the extension, and the recognized text is typed straight into the box
    /// through the normal text input path.
    /// </summary>
    internal static class VoiceTyping
    {
        internal const ushort VK_LWIN = 0x5B;
        internal const ushort VK_H = 0x48;

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion u;
        }

        // Sized for the largest member (MOUSEINPUT) so cbSize matches what SendInput expects on x64.
        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public MOUSEINPUT mi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

        /// <summary>
        /// The key sequence for Win+H: Win down, H down, H up, Win up. Pure, so the order (which
        /// matters — releasing Win first would type an "h" instead) is unit-tested.
        /// </summary>
        internal static (ushort Key, bool KeyUp)[] WinHSequence()
        {
            return new[]
            {
                (VK_LWIN, false),
                (VK_H, false),
                (VK_H, true),
                (VK_LWIN, true),
            };
        }

        /// <summary>
        /// Sends Win+H. The caller must have focused the target text box first — voice typing
        /// attaches to the control that owns keyboard focus when the panel opens.
        /// </summary>
        /// <returns>False when Windows rejected the input (e.g. a higher-integrity window is in front).</returns>
        public static bool Start()
        {
            try
            {
                var sequence = WinHSequence();
                var inputs = new INPUT[sequence.Length];
                for (int i = 0; i < sequence.Length; i++)
                {
                    inputs[i].type = INPUT_KEYBOARD;
                    inputs[i].u.ki.wVk = sequence[i].Key;
                    inputs[i].u.ki.dwFlags = sequence[i].KeyUp ? KEYEVENTF_KEYUP : 0;
                }

                uint sent = SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(INPUT)));
                return sent == inputs.Length;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"VoiceTyping.Start failed: {ex.Message}");
                return false;
            }
        }

        #region Listening state

        /// <summary>The Windows process that hosts the voice typing panel and records the microphone for it.</summary>
        internal const string HostExecutable = "TextInputHost.exe";

        private const int AudioSessionStateActive = 1;
        private const int ECapture = 1;
        private const int DEVICE_STATE_ACTIVE = 1;
        private const int CLSCTX_ALL = 23;

        /// <summary>
        /// Whether an audio session is voice typing recording right now. Its session stays in the list,
        /// inactive, after it stops, so the state matters as much as the owner. Pure, unit-tested.
        /// </summary>
        internal static bool IsListeningSession(int state, string sessionIdentifier)
        {
            return state == AudioSessionStateActive &&
                   sessionIdentifier != null &&
                   sessionIdentifier.IndexOf("\\" + HostExecutable, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>
        /// Whether Windows voice typing is listening. Windows has no API for it, so this looks for a
        /// running recording session of its host process on the active microphones; only the session
        /// list is read, no microphone is opened. Takes a few milliseconds and waits for the audio
        /// service: call it from a background thread. False when it cannot tell.
        /// </summary>
        public static bool IsListening()
        {
            IMMDeviceEnumerator enumerator = null;
            IMMDeviceCollection devices = null;
            try
            {
                enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
                if (enumerator.EnumAudioEndpoints(ECapture, DEVICE_STATE_ACTIVE, out devices) != 0 ||
                    devices.GetCount(out int count) != 0)
                {
                    return false;
                }

                for (int i = 0; i < count; i++)
                {
                    if (devices.Item(i, out IMMDevice device) != 0) continue;
                    try
                    {
                        if (HasListeningSession(device)) return true;
                    }
                    finally
                    {
                        Release(device);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"VoiceTyping.IsListening failed: {ex.Message}");
            }
            finally
            {
                Release(devices);
                Release(enumerator);
            }

            return false;
        }

        /// <summary>
        /// Stops voice typing with a second Win+H, which switches it off while it listens. Does nothing
        /// when it is not listening, where the same keys would start it. Call it from a background
        /// thread, like <see cref="IsListening"/>.
        /// </summary>
        /// <returns>True when the keys were sent.</returns>
        public static bool Stop()
        {
            return IsListening() && Start();
        }

        private static bool HasListeningSession(IMMDevice device)
        {
            object manager = null;
            IAudioSessionEnumerator sessions = null;
            try
            {
                Guid managerId = typeof(IAudioSessionManager2).GUID;
                if (device.Activate(ref managerId, CLSCTX_ALL, IntPtr.Zero, out manager) != 0 ||
                    ((IAudioSessionManager2)manager).GetSessionEnumerator(out sessions) != 0 ||
                    sessions.GetCount(out int count) != 0)
                {
                    return false;
                }

                for (int i = 0; i < count; i++)
                {
                    if (sessions.GetSession(i, out IAudioSessionControl2 session) != 0) continue;
                    try
                    {
                        if (session.GetState(out int state) == 0 &&
                            state == AudioSessionStateActive &&
                            session.GetSessionIdentifier(out string identifier) == 0 &&
                            IsListeningSession(state, identifier))
                        {
                            return true;
                        }
                    }
                    finally
                    {
                        Release(session);
                    }
                }

                return false;
            }
            finally
            {
                Release(sessions);
                Release(manager);
            }
        }

        private static void Release(object comObject)
        {
            if (comObject != null) Marshal.ReleaseComObject(comObject);
        }

        // Windows Core Audio. Only the methods used are spelled out; the placeholders before them keep
        // their place in the COM method table.

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        private class MMDeviceEnumerator
        {
        }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IMMDeviceCollection devices);
        }

        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceCollection
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int Item(int index, out IMMDevice device);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            [PreserveSig]
            int Activate(ref Guid interfaceId, int classContext, IntPtr activationParams,
                [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        }

        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionManager2
        {
            void GetAudioSessionControlPlaceholder();
            void GetSimpleAudioVolumePlaceholder();
            [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
        }

        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionEnumerator
        {
            [PreserveSig] int GetCount(out int count);
            [PreserveSig] int GetSession(int index, out IAudioSessionControl2 session);
        }

        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            void GetDisplayNamePlaceholder();
            void SetDisplayNamePlaceholder();
            void GetIconPathPlaceholder();
            void SetIconPathPlaceholder();
            void GetGroupingParamPlaceholder();
            void SetGroupingParamPlaceholder();
            void RegisterNotificationPlaceholder();
            void UnregisterNotificationPlaceholder();
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string identifier);
        }

        #endregion
    }
}
