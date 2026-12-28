using System.Numerics;
using System.Security.Cryptography;

namespace Nexus.Engine.ControlPlane;

/// <summary>
/// Makes WireGuard keys (RFC 7748). Only for creating a key, a few times in the life of a device: it is not made to
/// resist measurements of its running time, and nobody else can start it or measure it.
/// </summary>
public static class Curve25519
{
    static readonly BigInteger P = BigInteger.Pow(2, 255) - 19;

    public static (string Private, string Public) NewKeyPair()
    {
        var k = RandomNumberGenerator.GetBytes(32);
        k[0] &= 248;
        k[31] = (byte)((k[31] & 127) | 64);
        return (Convert.ToBase64String(k), PublicKey(Convert.ToBase64String(k)));
    }

    public static string PublicKey(string privateKey)
    {
        var k = Convert.FromBase64String(privateKey);
        if (k.Length != 32) throw new ArgumentException("A key has 32 bytes.", nameof(privateKey));
        k[0] &= 248;
        k[31] = (byte)((k[31] & 127) | 64);
        BigInteger x2 = 1, z2 = 0, x3 = 9, z3 = 1;
        int swap = 0;
        for (int t = 254; t >= 0; t--)
        {
            int bit = (k[t >> 3] >> (t & 7)) & 1;
            if ((swap ^ bit) == 1) { (x2, x3) = (x3, x2); (z2, z3) = (z3, z2); }
            swap = bit;
            BigInteger a = M(x2 + z2), aa = M(a * a), b = M(x2 - z2), bb = M(b * b), e = M(aa - bb), c = M(x3 + z3), d = M(x3 - z3), da = M(d * a), cb = M(c * b);
            x3 = M(BigInteger.Pow(da + cb, 2));
            z3 = M(9 * BigInteger.Pow(da - cb, 2));
            x2 = M(aa * bb);
            z2 = M(e * (aa + 121665 * e));
        }
        if (swap == 1) (x2, z2) = (x3, z3);
        var u = M(x2 * BigInteger.ModPow(z2, P - 2, P)).ToByteArray(isUnsigned: true);
        Array.Resize(ref u, 32);
        return Convert.ToBase64String(u);
    }

    static BigInteger M(BigInteger v) { v %= P; return v.Sign < 0 ? v + P : v; }
}
