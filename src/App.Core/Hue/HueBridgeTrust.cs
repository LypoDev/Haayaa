using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Haayaa.Core.Hue;

/// <summary>
/// Identité du pont. Son certificat porte son identifiant, et il est signé par une autorité de Philips Hue
/// (hue-roots.pem) : un autre appareil du réseau ne peut pas se faire passer pour lui et recevoir la clé de Haayaa.
/// </summary>
internal static class HueBridgeTrust
{
    private static readonly Lazy<X509Certificate2Collection> s_roots = new(() =>
    {
        using var stream = typeof(HueBridgeTrust).Assembly.GetManifestResourceStream("Haayaa.Core.Hue.hue-roots.pem")!;
        var roots = new X509Certificate2Collection();
        roots.ImportFromPem(new StreamReader(stream).ReadToEnd());
        return roots;
    });

    public static X509Certificate2Collection Roots => s_roots.Value;

    /// <summary>Le certificat est-il au nom de ce pont ?</summary>
    public static bool IsNamed(X509Certificate2 certificate, string bridgeId) =>
        string.Equals(certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false), bridgeId, StringComparison.OrdinalIgnoreCase);

    /// <summary>Le certificat est-il signé par l'une de ces autorités ?</summary>
    public static bool IsSignedBy(X509Certificate2 certificate, X509Certificate2Collection roots)
    {
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.AddRange(roots);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // le pont n'en publie pas
        return chain.Build(certificate);
    }

    /// <summary>Empreinte d'un certificat, retenue à l'association pour les anciens ponts qui signent le leur eux-mêmes.</summary>
    public static string Fingerprint(X509Certificate2 certificate) => certificate.GetCertHashString(HashAlgorithmName.SHA256);
}
