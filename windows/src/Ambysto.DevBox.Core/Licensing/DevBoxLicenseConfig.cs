using System;
using System.Collections.Generic;
using Ambysto.Kit.Licensing;

namespace Ambysto.DevBox.Core.Licensing;

public sealed record LicenseFacts(string Licensee, IReadOnlySet<string> ProductIds);
public sealed record LicenseCheckResult(LicenseFacts? License, string? RefusalReason);

public interface ILicenseCheck
{
    LicenseCheckResult Verify(string keyText);
}

public sealed class DevBoxLicenseConfig : ILicenseCheck
{
    public const string ProductId = "devbox";

    private static readonly LicenseVerifier Verifier = new();

    public static DevBoxLicenseConfig Instance { get; } = new();

    public LicenseCheckResult Verify(string keyText)
    {
        ArgumentNullException.ThrowIfNull(keyText);
        var result = Verifier.Verify(keyText);
        if (result.License is { } license)
        {
            var products = new HashSet<string>(StringComparer.Ordinal);
            foreach (var product in license.Products)
            {
                products.Add(ProductInfo.Id(product));
            }

            return new LicenseCheckResult(new LicenseFacts(license.Licensee, products), null);
        }

        var reasonText = result.Reason is { } reason
            ? LicenseReasonInfo.Message(reason)
            : "License key could not be verified.";
        return new LicenseCheckResult(null, reasonText);
    }
}
