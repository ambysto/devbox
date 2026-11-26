using System;
using System.IO;
using System.Text;
using Ambysto.Kit.Safety;

namespace Ambysto.DevBox.Core.Licensing;

public sealed record EntitlementSnapshot(
    bool IsPro,
    string? RegisteredTo,
    string? StatusMessage,
    Uri? PurchaseUrl,
    bool ShowPurchaseUi);

public sealed class EntitlementService
{
    public const string ProductId = DevBoxLicenseConfig.ProductId;
    public const string LicenseFileName = "license.key";

    private readonly string _storageDirectory;
    private readonly string _licenseFilePath;
    private readonly ILicenseCheck _licenseCheck;
    private readonly Uri? _purchaseUrl;

    public EntitlementService(
        string storageDirectory,
        ILicenseCheck? licenseCheck = null,
        bool devProOverride = false,
        Uri? purchaseUrl = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storageDirectory);
        _storageDirectory = storageDirectory;
        _licenseFilePath = Path.Combine(storageDirectory, LicenseFileName);
        _licenseCheck = licenseCheck ?? DevBoxLicenseConfig.Instance;
        _purchaseUrl = purchaseUrl;

        if (devProOverride)
        {
            Current = new EntitlementSnapshot(
                IsPro: true,
                RegisteredTo: "Development Pro Override",
                StatusMessage: null,
                PurchaseUrl: _purchaseUrl,
                ShowPurchaseUi: false);
            return;
        }

        Current = LoadSavedEntitlement();
    }

    public EntitlementSnapshot Current { get; private set; }

    public EntitlementSnapshot ActivateKey(string rawKeyText)
    {
        ArgumentNullException.ThrowIfNull(rawKeyText);
        var trimmed = rawKeyText.Trim();
        if (trimmed.Length == 0)
        {
            Current = BuildFreeSnapshot("Enter a valid Ambysto DevBox license key.");
            return Current;
        }

        var evaluated = EvaluateKey(trimmed);
        if (evaluated.IsPro)
        {
            Directory.CreateDirectory(_storageDirectory);
            if (!IsReparseOrUnsafe(_storageDirectory))
            {
                WriteAtomically(_licenseFilePath, trimmed);
            }
        }

        Current = evaluated;
        return Current;
    }

    public void DeactivateKey()
    {
        if (File.Exists(_licenseFilePath))
        {
            try
            {
                if (!IsReparseOrUnsafe(_licenseFilePath))
                {
                    WriteAtomically(_licenseFilePath, string.Empty);
                }
            }
            catch
            {
            }
        }

        Current = BuildFreeSnapshot(statusMessage: null);
    }

    private EntitlementSnapshot LoadSavedEntitlement()
    {
        if (!File.Exists(_licenseFilePath))
        {
            return BuildFreeSnapshot(statusMessage: null);
        }

        string saved;
        try
        {
            if (IsReparseOrUnsafe(_licenseFilePath))
            {
                return BuildFreeSnapshot(statusMessage: null);
            }

            saved = File.ReadAllText(_licenseFilePath, Encoding.UTF8).Trim();
        }
        catch
        {
            return BuildFreeSnapshot(statusMessage: null);
        }

        if (saved.Length == 0)
        {
            return BuildFreeSnapshot(statusMessage: null);
        }

        var evaluated = EvaluateKey(saved);
        return evaluated.IsPro ? evaluated : BuildFreeSnapshot(evaluated.StatusMessage);
    }

    private EntitlementSnapshot EvaluateKey(string trimmedKey)
    {
        LicenseCheckResult checkResult;
        try
        {
            checkResult = _licenseCheck.Verify(trimmedKey);
        }
        catch
        {
            return BuildFreeSnapshot("License key could not be verified.");
        }

        if (checkResult.License is not { } license)
        {
            var reason = string.IsNullOrWhiteSpace(checkResult.RefusalReason)
                ? "License key could not be verified."
                : checkResult.RefusalReason;
            return BuildFreeSnapshot(reason);
        }

        if ((!license.ProductIds.Contains(ProductId) && !license.ProductIds.Contains("bundle")) ||
            string.IsNullOrWhiteSpace(license.Licensee))
        {
            return BuildFreeSnapshot("This license key is not valid for Ambysto DevBox.");
        }

        return new EntitlementSnapshot(
            IsPro: true,
            RegisteredTo: license.Licensee.Trim(),
            StatusMessage: null,
            PurchaseUrl: _purchaseUrl,
            ShowPurchaseUi: false);
    }

    private EntitlementSnapshot BuildFreeSnapshot(string? statusMessage) =>
        new(
            IsPro: false,
            RegisteredTo: null,
            StatusMessage: statusMessage,
            PurchaseUrl: _purchaseUrl,
            ShowPurchaseUi: _purchaseUrl is not null);

    private static bool IsReparseOrUnsafe(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            {
                return true;
            }

            var facts = FileFacts.Read(path);
            return !facts.Succeeded || facts.FailureReason == RefusalReason.LinkOrSpecialFile;
        }
        catch
        {
            return true;
        }
    }

    private static void WriteAtomically(string path, string content)
    {
        var tmpPath = path + ".tmp";
        File.WriteAllText(tmpPath, content, Encoding.UTF8);
        File.Move(tmpPath, path, overwrite: true);
    }
}
