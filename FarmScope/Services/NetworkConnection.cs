using System.ComponentModel;
using System.Runtime.InteropServices;
using RASLogAggregator.Models;

namespace RASLogAggregator.Services;

/// <summary>
/// Monte un partage UNC (\\serveur\C$) avec un compte Windows explicite, et le démonte à la
/// libération. Toute erreur est levée, y compris 1219 (session déjà ouverte avec un autre
/// compte) : continuer lirait le serveur avec un compte qui n'est pas celui demandé.
/// </summary>
public sealed class NetworkConnection : IDisposable
{
    private const int ErrorSessionCredentialConflict = 1219;
    private readonly string _networkName;

    public NetworkConnection(string networkName, AdminCredential credential)
    {
        _networkName = networkName;

        var netResource = new NetResource
        {
            Scope = ResourceScope.GlobalNetwork,
            ResourceType = ResourceType.Disk,
            DisplayType = ResourceDisplaytype.Share,
            RemoteName = networkName
        };

        IntPtr passPtr = Marshal.SecureStringToGlobalAllocUnicode(credential.Password);
        int result;
        try
        {
            result = WNetAddConnection2(netResource, passPtr, credential.User, 0);
        }
        finally
        {
            Marshal.ZeroFreeGlobalAllocUnicode(passPtr);
        }

        if (result == ErrorSessionCredentialConflict)
            throw new Win32Exception(result, Loc.T("err_smb_conflict"));
        if (result != 0)
            throw new Win32Exception(result);
    }

    public void Dispose()
    {
        try { WNetCancelConnection2(_networkName, 0, false); } catch { /* best effort */ }
    }

    // System32 uniquement : une mpr.dll piégée à côté de l'exe recevrait le mot de passe.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetAddConnection2W")]
    private static extern int WNetAddConnection2(NetResource netResource, IntPtr password, string? username, int flags);

    // System32 uniquement : une mpr.dll piégée à côté de l'exe recevrait le mot de passe.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("mpr.dll", CharSet = CharSet.Unicode, EntryPoint = "WNetCancelConnection2W")]
    private static extern int WNetCancelConnection2(string name, int flags, bool force);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private class NetResource
    {
        public ResourceScope Scope;
        public ResourceType ResourceType;
        public ResourceDisplaytype DisplayType;
        public int Usage;
        public string? LocalName;
        public string? RemoteName;
        public string? Comment;
        public string? Provider;
    }

    private enum ResourceScope { Connected = 1, GlobalNetwork, Remembered, Recent, Context }
    private enum ResourceType { Any = 0, Disk = 1, Print = 2, Reserved = 8 }
    private enum ResourceDisplaytype { Generic, Domain, Server, Share, File, Group, Network, Root, Shareadmin, Directory, Tree, Ndscontainer }
}
