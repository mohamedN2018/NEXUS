using System.Security.Cryptography;
using System.Text;
using Nexus.Application;

namespace Nexus.Infrastructure;

/// <summary>DPAPI in the scope of the account running the service (LocalSystem when installed).</summary>
public sealed class DpapiProtector : ISecretProtector
{
    static readonly byte[] Purpose = "NEXUS tunnel secrets v1"u8.ToArray();
    public byte[] Protect(string plain) => ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Purpose, DataProtectionScope.CurrentUser);
    public string Unprotect(byte[] cipher) => Encoding.UTF8.GetString(ProtectedData.Unprotect(cipher, Purpose, DataProtectionScope.CurrentUser));
}
