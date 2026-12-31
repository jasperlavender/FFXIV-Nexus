using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Nexus.Shared.Security;

/// <summary>
/// A private certificate authority made on this PC. Its key is encrypted for this Windows account and
/// never leaves it. The tablet trusts only the public half.
/// </summary>
public sealed class Certificates(AppPaths paths)
{
    private static readonly byte[] Entropy = "Nexus.LocalCA.v1"u8.ToArray();
    private string CaCer => Path.Combine(paths.Certs, "nexus-ca.crt");
    private string CaKey => Path.Combine(paths.Certs, "nexus-ca.key.dpapi");

    public string PublicCaFile => CaCer;

    public X509Certificate2 Authority()
    {
        if (File.Exists(CaCer) && File.Exists(CaKey))
        {
            try
            {
                using var pub = X509CertificateLoader.LoadCertificateFromFile(CaCer);
                using var key = ECDsa.Create();
                key.ImportPkcs8PrivateKey(ProtectedData.Unprotect(File.ReadAllBytes(CaKey), Entropy, DataProtectionScope.CurrentUser), out _);
                if (pub.NotAfter > DateTime.Now.AddDays(30)) return pub.CopyWithPrivateKey(key);
                Log.Warn("The private certificate is about to expire. Making a new one; the tablet must be set up again.");
            }
            catch (CryptographicException e)
            {
                Log.Error("The private certificate can't be opened by this Windows account. Making a new one; the tablet must be set up again", e);
            }
        }
        return CreateAuthority();
    }

    private X509Certificate2 CreateAuthority()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(3));
        var req = new CertificateRequest($"CN=Nexus Local CA {id}, O=Nexus (this PC only)", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        req.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(req.PublicKey, false));
        req.CertificateExtensions.Add(HomeOnly());
        var ca = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        File.WriteAllBytes(CaKey, ProtectedData.Protect(key.ExportPkcs8PrivateKey(), Entropy, DataProtectionScope.CurrentUser));
        File.WriteAllText(CaCer, ca.ExportCertificatePem());
        Log.Info("Created the private certificate authority.");
        return ca;
    }

    private const string NameConstraints = "2.5.29.30";

    /// <summary>
    /// Limits the authority to home-network addresses and .local names. A tablet that trusts it still can't be
    /// fooled about any website, even if someone copied the key. Authorities made before 1.1 don't have this.
    /// </summary>
    private static X509Extension HomeOnly()
    {
        var w = new AsnWriter(AsnEncodingRules.DER);
        using (w.PushSequence())
        using (w.PushSequence(new Asn1Tag(TagClass.ContextSpecific, 0)))
        {
            foreach (var n in new[] { "local", "localhost" })
                using (w.PushSequence()) w.WriteCharacterString(UniversalTagNumber.IA5String, n, new Asn1Tag(TagClass.ContextSpecific, 2));
            foreach (var (net, mask) in new[] { ("10.0.0.0", "255.0.0.0"), ("172.16.0.0", "255.240.0.0"), ("192.168.0.0", "255.255.0.0"), ("127.0.0.0", "255.0.0.0") })
                using (w.PushSequence()) w.WriteOctetString([.. IPAddress.Parse(net).GetAddressBytes(), .. IPAddress.Parse(mask).GetAddressBytes()], new Asn1Tag(TagClass.ContextSpecific, 7));
        }
        return new X509Extension(NameConstraints, w.Encode(), true);
    }

    /// <summary>Shown in settings so the copy on the tablet can be compared.</summary>
    public string? Fingerprint()
    {
        if (!File.Exists(CaCer)) return null;
        using var c = X509CertificateLoader.LoadCertificateFromFile(CaCer);
        return string.Join(' ', Convert.ToHexString(c.GetCertHash(HashAlgorithmName.SHA256)).Chunk(4).Select(x => new string(x)));
    }

    /// <summary>A one-year server certificate for the names and addresses the tablet may use. Made fresh at each start.</summary>
    public X509Certificate2 ServerCertificate(IEnumerable<string> dnsNames, IEnumerable<IPAddress> addresses)
    {
        using var ca = Authority();
        if (ca.Extensions.Any(e => e.Oid?.Value == NameConstraints))
            dnsNames = dnsNames.Where(n => n.Equals("localhost", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".local", StringComparison.OrdinalIgnoreCase));
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=Nexus", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var san = new SubjectAlternativeNameBuilder();
        foreach (var n in dnsNames.Distinct(StringComparer.OrdinalIgnoreCase)) san.AddDnsName(n);
        foreach (var a in addresses.Distinct()) san.AddIpAddress(a);
        req.CertificateExtensions.Add(san.Build());
        req.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));
        using var cert = req.Create(ca, DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(365), RandomNumberGenerator.GetBytes(12));
        using var full = cert.CopyWithPrivateKey(key);
        // Windows TLS needs a persisted-style key handle, so round-trip through PKCS#12.
        return X509CertificateLoader.LoadPkcs12(full.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.UserKeySet);
    }
}
