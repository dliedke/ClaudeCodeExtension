/* *******************************************************************************************************************
 * Application: ClaudeCodeExtension
 *
 * Autor:  Daniel Carvalho Liedke / Claude Code
 *
 * Copyright © Daniel Carvalho Liedke 2026
 * Usage and reproduction in any manner whatsoever without the written permission of Daniel Carvalho Liedke is strictly forbidden.
 *
 * Purpose: Native chat composer microphone button: opens Windows voice typing (Win+H) on the focused prompt box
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
    }
}
