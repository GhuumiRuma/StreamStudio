using System.Runtime.InteropServices;

namespace StreamStudio.Core.Tools;

/// <summary>
/// Checks a file's Windows code signature (WinVerifyTrust), offline: no revocation check and no downloads. Used to
/// note in the log that game capture's files carry the OBS Project's signature; their pinned fingerprints are what
/// decide whether they're used.
/// </summary>
internal static unsafe partial class Authenticode
{
    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdCacheOnlyUrlRetrieval = 0x1000;

    private static readonly Guid GenericVerifyV2 = new(0x00AAC56B, 0xCD44, 0x11D0, 0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE);

    /// <returns>0 when the file has a valid signature from a trusted publisher; otherwise WinVerifyTrust's error
    /// (for example 0x800B0100 when it isn't signed).</returns>
    public static int Verify(string path)
    {
        fixed (char* filePath = path)
        {
            var file = new WintrustFileInfo { Size = (uint)sizeof(WintrustFileInfo), FilePath = filePath };
            var data = new WintrustData
            {
                Size = (uint)sizeof(WintrustData),
                UiChoice = WtdUiNone,
                RevocationChecks = WtdRevokeNone,
                UnionChoice = WtdChoiceFile,
                File = &file,
                StateAction = WtdStateActionVerify,
                ProviderFlags = WtdCacheOnlyUrlRetrieval,
            };
            var action = GenericVerifyV2;
            var result = WinVerifyTrust(-1, &action, &data);
            data.StateAction = WtdStateActionClose;
            _ = WinVerifyTrust(-1, &action, &data);
            return result;
        }
    }

    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(nint window, Guid* action, WintrustData* data);

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustFileInfo
    {
        public uint Size;
        public char* FilePath;
        public nint File;
        public Guid* KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WintrustData
    {
        public uint Size;
        public nint PolicyCallbackData;
        public nint SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public WintrustFileInfo* File;
        public uint StateAction;
        public nint StateData;
        public nint UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
        public nint SignatureSettings;
    }
}
