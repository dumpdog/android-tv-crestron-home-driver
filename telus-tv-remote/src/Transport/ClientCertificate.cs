using System;
using System.IO;
using System.Security.Cryptography.X509Certificates;
using Org.BouncyCastle.Asn1.X509;
using Org.BouncyCastle.Crypto;
using Org.BouncyCastle.Crypto.Generators;
using Org.BouncyCastle.Crypto.Operators;
using Org.BouncyCastle.Math;
using Org.BouncyCastle.Pkcs;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.X509;

namespace AndroidTvRemote.Transport
{
    // Generates/loads the persistent client certificate used to identify
    // this driver instance to a specific TV. Equivalent to
    // certificate_generator.py in the androidtvremote2 reference: a
    // self-signed 2048-bit RSA / SHA-256 cert, ~10 year validity.
    //
    // Built with BouncyCastle (the Org.BouncyCastle.* namespace, from the
    // Portable.BouncyCastle package specifically -- see below) rather than
    // System.Security.Cryptography.X509Certificates.CertificateRequest:
    // confirmed live on a real Crestron MC4-R processor that its Mono-based
    // driver runtime doesn't implement CertificateRequest at all
    // (TypeLoadException at the call site), despite this compiling cleanly
    // against net472 reference assemblies -- see README.md "Open questions
    // for the Crestron side" #1.
    //
    // Portable.BouncyCastle specifically, not the newer BouncyCastle.
    // Cryptography package: also confirmed live that the newer package
    // fails the same way, but for a different reason -- its own compiled
    // types use IsReadOnlyAttribute (readonly structs/in-parameters, a
    // performance-oriented C# 7.2+ pattern used throughout its 2.x
    // rewrite), which the driver host's sandbox rejects exactly like it
    // does RefSafetyRulesAttribute. Portable.BouncyCastle predates that
    // pattern entirely (confirmed by reflecting on its own compiled net40
    // build: zero IsReadOnlyAttribute usages anywhere in it) and exposes
    // the identical Org.BouncyCastle.* API used below, so switching was a
    // package-reference change, not a rewrite.
    //
    // X509Certificate2 itself (loading the resulting PFX bytes for actual
    // TLS use) is a far more foundational API and is expected to work
    // everywhere CertificateRequest doesn't -- not yet independently
    // confirmed on-processor beyond this file's own fix landing.
    public static class ClientCertificate
    {
        // LoadOrCreate persists/reloads the raw BouncyCastle-produced PKCS12
        // bytes directly, and always imports via the byte-array
        // X509Certificate2 constructor -- never through
        // X509Certificate2.Export(X509ContentType.Pfx) re-saved to disk and
        // reloaded via the file-path constructor. Confirmed on real
        // hardware: that round trip fails on reload with
        // CryptographicException ("MonoBtlsPkcs12.Import failed") under
        // Mono's BTLS-backed X509 implementation, even though the exact same
        // raw bytes import fine via the byte-array constructor immediately
        // after creation. Whatever Mono's own re-export produces isn't
        // reliably re-importable by its own BTLS PKCS12 parser here.
        public static X509Certificate2 LoadOrCreate(string pfxPath, string commonName)
        {
            byte[] pfxBytes;
            if (File.Exists(pfxPath))
            {
                pfxBytes = File.ReadAllBytes(pfxPath);
            }
            else
            {
                pfxBytes = CreatePfxBytes(commonName);
                File.WriteAllBytes(pfxPath, pfxBytes);
            }

            return new X509Certificate2(pfxBytes, (string)null, X509KeyStorageFlags.Exportable);
        }

        public static X509Certificate2 Create(string commonName)
        {
            return new X509Certificate2(CreatePfxBytes(commonName), (string)null, X509KeyStorageFlags.Exportable);
        }

        private static byte[] CreatePfxBytes(string commonName)
        {
            var random = new SecureRandom();

            var keyGen = new RsaKeyPairGenerator();
            keyGen.Init(new KeyGenerationParameters(random, 2048));
            AsymmetricCipherKeyPair keyPair = keyGen.GenerateKeyPair();

            var subject = new X509Name($"CN={commonName}");
            var certGen = new X509V3CertificateGenerator();
            // Serial number and basic constraints are cosmetic here, not
            // protocol-relevant -- see the modulus/exponent note below.
            certGen.SetSerialNumber(BigInteger.ValueOf(DateTimeOffset.UtcNow.Ticks));
            certGen.SetIssuerDN(subject);
            certGen.SetSubjectDN(subject);
            certGen.SetNotBefore(DateTime.UtcNow);
            certGen.SetNotAfter(DateTime.UtcNow.AddDays(10 * 365));
            certGen.SetPublicKey(keyPair.Public);

            var signatureFactory = new Asn1SignatureFactory("SHA256WITHRSA", keyPair.Private, random);
            Org.BouncyCastle.X509.X509Certificate bcCert = certGen.Generate(signatureFactory);

            var pkcs12 = new Pkcs12StoreBuilder().Build();
            var certEntry = new X509CertificateEntry(bcCert);
            pkcs12.SetCertificateEntry(commonName, certEntry);
            pkcs12.SetKeyEntry(commonName, new AsymmetricKeyEntry(keyPair.Private), new[] { certEntry });

            using var pfxStream = new MemoryStream();
            pkcs12.Save(pfxStream, Array.Empty<char>(), random);
            return pfxStream.ToArray();
        }

        // Raw big-endian modulus/exponent bytes, used for the pairing
        // secret hash (see AndroidTvRemoteClient.ComputePairingSecret).
        // These are the same bytes the Python implementation reconstructs
        // via bytes.fromhex(f"{n:X}") on the certificate's public numbers.
        public static (byte[] Modulus, byte[] Exponent) GetRsaPublicNumbers(X509Certificate2 cert)
        {
            using var rsa = cert.GetRSAPublicKey() ?? throw new InvalidOperationException("Certificate has no RSA public key");
            var parameters = rsa.ExportParameters(false);
            return (parameters.Modulus, parameters.Exponent);
        }
    }
}
