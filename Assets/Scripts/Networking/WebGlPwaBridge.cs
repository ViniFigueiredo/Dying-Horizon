using DyingHorizon.Shared.Components;
#if UNITY_WEBGL && !UNITY_EDITOR
using System;
using System.Runtime.InteropServices;
using System.Text;
#endif

namespace DyingHorizon.Client
{
    public struct MobileInputSample
    {
        public float MoveX;
        public float MoveY;
        public float AimX;
        public float AimY;
        public byte ActionFlags;
        public sbyte RequestedWeaponSlot;
        public bool IsMobileMode;
        public byte QuickUseSlot;
    }

    // WebGL .jslib P/Invoke bridge; compiles as no-ops outside WebGL player builds.
    internal static class WebGlPwaBridge
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        private static readonly byte[] UrlBuffer = new byte[512];
        private static readonly byte[] NameBuffer = new byte[128];
        private static readonly byte[] ErrorBuffer = new byte[512];
        private static readonly float[] MobileInputBuffer = new float[8];

        [DllImport("__Internal")]
        private static extern int DH_WsConnect(string url);

        [DllImport("__Internal")]
        private static extern int DH_WsSend(byte[] data, int length);

        [DllImport("__Internal")]
        private static extern void DH_WsClose();

        [DllImport("__Internal")]
        private static extern int DH_WsGetState();

        [DllImport("__Internal")]
        private static extern int DH_WsGetLastError([Out] byte[] dest, int maxLen);

        [DllImport("__Internal")]
        private static extern int DH_WsPeekNextPacketSize();

        [DllImport("__Internal")]
        private static extern int DH_WsDequeuePacket([Out] byte[] dest, int maxLen);

        [DllImport("__Internal")]
        private static extern int DH_GetAutoServerUrl([Out] byte[] dest, int maxLen);

        [DllImport("__Internal")]
        private static extern int DH_GetAutoPlayerName([Out] byte[] dest, int maxLen);

        [DllImport("__Internal")]
        private static extern int DH_GetMobileInputState([Out] float[] outFloats);

        [DllImport("__Internal")]
        private static extern void DH_SetHudContext(int isDead, int activeWeaponSlot, int onlinePlayers, int isBleeding, int bandageCount);
#endif

        public static bool WsConnect(string url)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return DH_WsConnect(url ?? string.Empty) != 0;
#else
            return false;
#endif
        }

        public static bool WsSend(byte[] data, int length)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (data == null || length <= 0 || length > data.Length)
            {
                return false;
            }

            return DH_WsSend(data, length) != 0;
#else
            return false;
#endif
        }

        public static void WsClose()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            DH_WsClose();
#endif
        }

        public static int WsGetState()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return DH_WsGetState();
#else
            return 0;
#endif
        }

        public static string WsGetLastError()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            int len = DH_WsGetLastError(ErrorBuffer, ErrorBuffer.Length);
            if (len <= 0)
            {
                return null;
            }

            if (len > ErrorBuffer.Length)
            {
                len = ErrorBuffer.Length;
            }

            return Encoding.UTF8.GetString(ErrorBuffer, 0, len);
#else
            return null;
#endif
        }

        public static int WsPeekNextPacketSize()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return DH_WsPeekNextPacketSize();
#else
            return 0;
#endif
        }

        public static int WsDequeuePacket(byte[] dest, int maxLen)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (dest == null || maxLen <= 0)
            {
                return 0;
            }

            int safeMax = maxLen > dest.Length ? dest.Length : maxLen;
            return DH_WsDequeuePacket(dest, safeMax);
#else
            return 0;
#endif
        }

        public static string GetAutoServerUrl()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            int len = DH_GetAutoServerUrl(UrlBuffer, UrlBuffer.Length);
            if (len <= 0)
            {
                return null;
            }

            if (len > UrlBuffer.Length)
            {
                len = UrlBuffer.Length;
            }

            return Encoding.UTF8.GetString(UrlBuffer, 0, len);
#else
            return null;
#endif
        }

        public static string GetAutoPlayerName()
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            int len = DH_GetAutoPlayerName(NameBuffer, NameBuffer.Length);
            if (len <= 0)
            {
                return null;
            }

            if (len > NameBuffer.Length)
            {
                len = NameBuffer.Length;
            }

            return Encoding.UTF8.GetString(NameBuffer, 0, len);
#else
            return null;
#endif
        }

        public static bool TryReadMobileInput(out MobileInputSample sample)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            if (DH_GetMobileInputState(MobileInputBuffer) == 0)
            {
                sample = default;
                sample.RequestedWeaponSlot = PlayerInputState.WeaponSlotNoChange;
                sample.QuickUseSlot = QuickUseSlot.None;
                return false;
            }

            int rawSlot = (int)Math.Round(MobileInputBuffer[5]);
            sbyte slot = rawSlot >= sbyte.MinValue && rawSlot <= sbyte.MaxValue
                ? (sbyte)rawSlot
                : PlayerInputState.WeaponSlotNoChange;

            int rawQuickUse = (int)Math.Round(MobileInputBuffer[7]);
            byte quickUse = rawQuickUse >= 0 && rawQuickUse <= 255 ? (byte)rawQuickUse : QuickUseSlot.None;

            sample = new MobileInputSample
            {
                MoveX = MobileInputBuffer[0],
                MoveY = MobileInputBuffer[1],
                AimX = MobileInputBuffer[2],
                AimY = MobileInputBuffer[3],
                ActionFlags = (byte)((int)MobileInputBuffer[4] & 0xFF),
                RequestedWeaponSlot = slot,
                IsMobileMode = MobileInputBuffer[6] > 0.5f,
                QuickUseSlot = quickUse
            };
            return true;
#else
            sample = default;
            sample.RequestedWeaponSlot = PlayerInputState.WeaponSlotNoChange;
            sample.QuickUseSlot = QuickUseSlot.None;
            return false;
#endif
        }

        public static void SetHudContext(bool isDead, int activeWeaponSlot, int onlinePlayers, bool isBleeding = false, int bandageCount = 0)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            DH_SetHudContext(isDead ? 1 : 0, activeWeaponSlot, onlinePlayers, isBleeding ? 1 : 0, bandageCount);
#endif
        }
    }
}
