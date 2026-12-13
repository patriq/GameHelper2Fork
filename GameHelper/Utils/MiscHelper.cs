// <copyright file="MiscHelper.cs" company="None">
// Copyright (c) None. All rights reserved.
// </copyright>

namespace GameHelper.Utils
{
    using ClickableTransparentOverlay.Win32;
    using System;
    using System.Collections.Generic;
    using System.Diagnostics;
    using System.Linq;
    using System.Runtime.InteropServices;
    using System.Threading.Tasks;

    /// <summary>
    ///     Util class to send keyboard/mouse keys to the game.
    /// </summary>
    public static class MiscHelper
    {
        private static readonly Random Rand = new();
        private static readonly Stopwatch DelayBetweenKeys = Stopwatch.StartNew();
        private static Task<IntPtr>? sendingMessage;

        internal static void ActiveSkillGemDataParser(
            uint unknownIdAndEquipmentInfo,
            out bool isUserEquipped,
            out byte Unknown0,
            out byte socketIndex,
            out byte linkId,
            out byte inventoryName,
            out uint activeSkillGemUnknownId)
        {
            activeSkillGemUnknownId = unknownIdAndEquipmentInfo >> 0x10;
            unknownIdAndEquipmentInfo &= 0x0000FFFF;

            inventoryName = (byte)((unknownIdAndEquipmentInfo & 0x007F) + 1);
            unknownIdAndEquipmentInfo >>= 0x07;

            linkId = (byte)(unknownIdAndEquipmentInfo & 0x07);
            unknownIdAndEquipmentInfo >>= 0x03;

            socketIndex = (byte)(unknownIdAndEquipmentInfo & 0x07);
            unknownIdAndEquipmentInfo >>= 0x03;

            Unknown0 = (byte)(unknownIdAndEquipmentInfo & 0x03);
            unknownIdAndEquipmentInfo >>= 0x02;

            isUserEquipped = unknownIdAndEquipmentInfo > 0;
        }

        internal static bool TryConvertStringToImGuiGlyphRanges(string data, out ushort[] ranges)
        {
            if (string.IsNullOrEmpty(data))
            {
                ranges = Array.Empty<ushort>();
                return false;
            }

            var intsInHex = data.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            ranges = new ushort[intsInHex.Length];
            for (var i = 0; i < intsInHex.Length; i++)
            {
                try
                {
                    ranges[i] = (ushort)Convert.ToInt32(intsInHex[i], 16);
                }
                catch (Exception)
                {
                    return false;
                }
            }

            return ranges[^1] == 0x00;
        }

        /// <summary>
        ///     Utility function that returns randomly generated string.
        /// </summary>
        /// <returns>randomly generated string.</returns>
        internal static string GenerateRandomString()
        {
            //more common letters!
            const string characters = "qwertyuiopasdfghjklzxcvbnm" + "eioadfc";
            var random = new Random();

            char GetRandomCharacter()
            {
                return characters[random.Next(0, characters.Length)];
            }

            string GetWord()
            {
                return char.ToUpperInvariant(GetRandomCharacter()) +
                       new string(Enumerable.Range(0, random.Next(5, 10))
                                            .Select(_ => GetRandomCharacter())
                                            .ToArray());
            }

            return string.Join(' ', Enumerable.Range(0, random.Next(1, 4)).Select(_ => GetWord()));
        }

        /// <summary>
        ///     Releases the key in the game. There is a hard delay of 30ms - 40ms
        ///     between Key releases to make sure game doesn't kick us for
        ///     too many key-presses.
        /// </summary>
        /// <param name="key">key to release.</param>
        /// <returns>Is the key actually pressed or not.</returns>
        public static bool KeyUp(VK key)
        {
            if (Core.GHSettings.EnableControllerMode)
            {
                return false;
            }

            if (sendingMessage != null && !sendingMessage.IsCompleted)
            {
                return false;
            }

            if (DelayBetweenKeys.ElapsedMilliseconds >= Core.GHSettings.KeyPressTimeout + Rand.Next() % 10)
            {
                DelayBetweenKeys.Restart();
            }
            else
            {
                return false;
            }

            if (Core.Process.Address != IntPtr.Zero)
            {
                if (TryMapVkToLinuxKeyCode(key, out ushort linuxCode))
                {
                    sendingMessage = Task.Run(() =>
                    {
                        LinuxUInputKeyboard.KeyPress(linuxCode);
                        return IntPtr.Zero;
                    });
                    return true;
                }
            }

            return false;
        }

        private static bool TryMapVkToLinuxKeyCode(VK key, out ushort linuxCode)
        {
            // Linux evdev keycodes from <linux/input-event-codes.h>
            int vk = (int)key;
            if (vk >= 0x31 && vk <= 0x39)
            {
                linuxCode = (ushort)(vk - 0x31 + 2); // KEY_1 (2) .. KEY_9 (10)
                return true;
            }

            if (vk >= 0x70 && vk <= 0x79)
            {
                linuxCode = (ushort)(vk - 0x70 + 59); // KEY_F1 (59) .. KEY_F10 (68)
                return true;
            }

            linuxCode = key switch
            {
                VK.KEY_0 => 11,
                VK.F11 => 87,
                VK.F12 => 88,
                VK.BACK => 14,
                VK.TAB => 15,
                VK.RETURN => 28,
                VK.ESCAPE => 1,
                VK.SPACE => 57,
                VK.SHIFT => 42,
                VK.CONTROL => 29,
                VK.MENU => 56,
                VK.KEY_Q => 16,
                VK.KEY_W => 17,
                VK.KEY_E => 18,
                VK.KEY_R => 19,
                VK.KEY_T => 20,
                VK.KEY_Y => 21,
                VK.KEY_U => 22,
                VK.KEY_I => 23,
                VK.KEY_O => 24,
                VK.KEY_P => 25,
                VK.KEY_A => 30,
                VK.KEY_S => 31,
                VK.KEY_D => 32,
                VK.KEY_F => 33,
                VK.KEY_G => 34,
                VK.KEY_H => 35,
                VK.KEY_J => 36,
                VK.KEY_K => 37,
                VK.KEY_L => 38,
                VK.KEY_Z => 44,
                VK.KEY_X => 45,
                VK.KEY_C => 46,
                VK.KEY_V => 47,
                VK.KEY_B => 48,
                VK.KEY_N => 49,
                VK.KEY_M => 50,
                _ => 0
            };

            return linuxCode != 0;
        }

        /// <summary>
        ///     Kills the IPV4 TCP Connection for the process.
        /// </summary>
        /// <param name="processId">process Id whos tcp connection to kill.</param>
        public static void KillTCPConnectionForProcess(uint processId)
        {
            // Requires CAP_NET_ADMIN on `ss` (e.g. `sudo setcap cap_net_admin=eip /usr/bin/ss`).
            try
            {
                using var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "ss",
                    Arguments = "-K dport = 6112 or dport = 20481",
                    UseShellExecute = false,
                    CreateNoWindow = true
                });
            }
            catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = false)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        [DllImport("iphlpapi.dll", SetLastError = true)]
        private static extern uint GetExtendedTcpTable(
            IntPtr pTcpTable,
            ref int dwOutBufLen,
            bool sort,
            int ipVersion,
            TcpTableClass tblClass,
            uint reserved = 0
        );

        [DllImport("iphlpapi.dll")] private static extern int SetTcpEntry(IntPtr pTcprow);

        private enum TcpTableClass
        {
            TcpTableBasicListener,
            TcpTableBasicConnections,
            TcpTableBasicAll,
            TcpTableOwnerPidListener,
            TcpTableOwnerPidConnections,
            TcpTableOwnerPidAll,
            TcpTableOwnerModuleListener,
            TcpTableOwnerModuleConnections,
            TcpTableOwnerModuleAll
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MibTcprowOwnerPid
        {
            public uint State;
            public readonly uint LocalAddr;

            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
            public readonly byte[] LocalPort;

            public readonly uint RemoteAddr;

            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 4)]
            public readonly byte[] RemotePort;

            public readonly uint OwningPid;
        }

        [StructLayout(LayoutKind.Sequential)]
        private readonly struct MibTcptableOwnerPid
        {
            public readonly uint DwNumEntries;
            private readonly MibTcprowOwnerPid table;
        }
    }
}