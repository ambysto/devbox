using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Ambysto.DevBox.Core.Agents;
using Ambysto.DevBox.Core.Containers;
using Ambysto.DevBox.Core.Licensing;
using Ambysto.DevBox.Core.Ports;
using Ambysto.DevBox.Core.Pro;
using Ambysto.DevBox.Core.Suite;
using Ambysto.Kit.Processes;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace Ambysto.DevBox.Core.Tests;

[TestClass]
public sealed class SuiteProAndLicensingTests
{
    [TestMethod]
    public void SuiteFolderArgument_AcceptsSubfolderInTempAndRejectsRootTraversalAndReparsePoints()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"devbox-suite-root-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var validSub = Path.Combine(tempRoot, "qa-suite");
            Directory.CreateDirectory(validSub);

            var resolved = SuiteFolderArgument.TryResolveTempSuiteFolder(validSub, tempRoot);
            Assert.IsNotNull(resolved);

            // Reject tempRoot itself
            Assert.IsNull(SuiteFolderArgument.TryResolveTempSuiteFolder(tempRoot, tempRoot));

            // Reject .. traversal outside tempRoot
            var traversal = Path.Combine(tempRoot, "..", "outside-suite");
            Assert.IsNull(SuiteFolderArgument.TryResolveTempSuiteFolder(traversal, tempRoot));

            // Reject reparse point directory inside tempRoot
            var targetDir = Path.Combine(tempRoot, "real-dir");
            var junctionDir = Path.Combine(tempRoot, "junction-dir");
            Directory.CreateDirectory(targetDir);
            if (TryCreateDirectoryJunction(junctionDir, targetDir))
            {
                Assert.IsNull(SuiteFolderArgument.TryResolveTempSuiteFolder(junctionDir, tempRoot));
            }
        }
        finally
        {
            TryDeleteDirectoryTree(tempRoot);
        }
    }

    [TestMethod]
    public void SuiteGlanceWriter_WritesOnlyFourFixedLabelsOmitsNullContainersAndApplies150sWatchdog()
    {
        var tempSuiteDir = Path.Combine(Path.GetTempPath(), $"devbox-glance-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempSuiteDir);
        try
        {
            var t0 = new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero);
            var countsAll = new DevBoxCounts(
                ListeningServers: 4,
                OpenToNetwork: 1,
                RunningContainers: 2,
                BusyAgents: 1,
                HasRunawayAgent: false,
                HasUnseenProAlert: false);

            var recordAll = SuiteGlanceWriter.BuildRecord(countsAll, t0, t0.AddSeconds(10));
            Assert.AreEqual("devbox", recordAll.AppId);
            Assert.AreEqual("ok", recordAll.Level);
            Assert.AreEqual(4, recordAll.Metrics.Count);
            Assert.AreEqual("Servers", recordAll.Metrics[0].Label);
            Assert.AreEqual(4, recordAll.Metrics[0].Value);
            Assert.AreEqual("Open to network", recordAll.Metrics[1].Label);
            Assert.AreEqual(1, recordAll.Metrics[1].Value);
            Assert.AreEqual("Containers", recordAll.Metrics[2].Label);
            Assert.AreEqual(2, recordAll.Metrics[2].Value);
            Assert.AreEqual("Agents busy", recordAll.Metrics[3].Label);
            Assert.AreEqual(1, recordAll.Metrics[3].Value);

            // Omit Containers when RunningContainers is null
            var countsNoContainers = new DevBoxCounts(3, 0, null, 2, HasRunawayAgent: true, HasUnseenProAlert: false);
            var recordNoContainers = SuiteGlanceWriter.BuildRecord(countsNoContainers, t0, t0.AddSeconds(5));
            Assert.AreEqual("alert", recordNoContainers.Level);
            Assert.AreEqual(3, recordNoContainers.Metrics.Count);
            foreach (var m in recordNoContainers.Metrics)
            {
                Assert.AreNotEqual("Containers", m.Label);
            }

            // 150s watchdog clears Metrics while preserving Level
            var staleRecord = SuiteGlanceWriter.BuildRecord(countsNoContainers, t0, t0.AddSeconds(150));
            Assert.AreEqual("alert", staleRecord.Level);
            Assert.AreEqual(0, staleRecord.Metrics.Count);

            // Publish writes JSON with only fixed labels and counts (kills hand mutation g)
            var writer = new SuiteGlanceWriter(tempSuiteDir);
            writer.Publish(countsAll, t0, t0.AddSeconds(10));
            Assert.IsTrue(File.Exists(writer.GlanceFilePath));
            var json = File.ReadAllText(writer.GlanceFilePath);
            StringAssert.Contains(json, "Servers");
            StringAssert.Contains(json, "Open to network");
            StringAssert.Contains(json, "Containers");
            StringAssert.Contains(json, "Agents busy");
            Assert.IsFalse(json.Contains("node.exe", StringComparison.OrdinalIgnoreCase));
            Assert.IsFalse(json.Contains("my-webapp", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            TryDeleteDirectoryTree(tempSuiteDir);
        }
    }

    [TestMethod]
    public void Licensing_VerifiesDevBoxProductIdActivatesDeactivatesAndHonorsOverride()
    {
        Assert.AreEqual("devbox", ReadConfigProductId());

        var tempLicenseDir = Path.Combine(Path.GetTempPath(), $"devbox-lic-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempLicenseDir);
        try
        {
            var fakeCheck = new FakeLicenseCheck();
            var service = new EntitlementService(tempLicenseDir, fakeCheck, devProOverride: false, purchaseUrl: null);

            Assert.IsFalse(service.Current.IsPro);
            Assert.IsFalse(service.Current.ShowPurchaseUi);

            var validSnap = service.ActivateKey("VALID-DEVBOX-KEY");
            Assert.IsTrue(validSnap.IsPro);
            Assert.AreEqual("Alice Dev", validSnap.RegisteredTo);

            // Reload from disk
            var reloaded = new EntitlementService(tempLicenseDir, fakeCheck, devProOverride: false, purchaseUrl: null);
            Assert.IsTrue(reloaded.Current.IsPro);
            Assert.AreEqual("Alice Dev", reloaded.Current.RegisteredTo);

            // Deactivate
            service.DeactivateKey();
            Assert.IsFalse(service.Current.IsPro);

            // Wrong product key ("optimer") refused
            var wrongProductSnap = service.ActivateKey("WRONG-PRODUCT-KEY");
            Assert.IsFalse(wrongProductSnap.IsPro);

            // devProOverride honors Pro
            var overrideService = new EntitlementService(tempLicenseDir, fakeCheck, devProOverride: true, purchaseUrl: null);
            Assert.IsTrue(overrideService.Current.IsPro);
        }
        finally
        {
            TryDeleteDirectoryTree(tempLicenseDir);
        }
    }

    [TestMethod]
    public void LoginItem_TurnsOnAndOffInTempRegistryKeyAndRejectsRelativePath()
    {
        var tempKeyPath = $@"Software\Ambysto\DevBoxTests\{Guid.NewGuid():N}";
        try
        {
            AssertThrows<ArgumentException>(() => _ = new LoginItem(@"relative\AmbystoDevBox.exe", tempKeyPath));

            var exePath = @"C:\Users\alice\AppData\Local\Programs\Ambysto DevBox\AmbystoDevBox.exe";
            var loginItem = new LoginItem(exePath, tempKeyPath);

            Assert.IsFalse(loginItem.IsOn);
            loginItem.TurnOn();
            Assert.IsTrue(loginItem.IsOn);

            loginItem.TurnOff();
            Assert.IsFalse(loginItem.IsOn);
        }
        finally
        {
            Registry.CurrentUser.DeleteSubKeyTree(tempKeyPath, throwOnMissingSubKey: false);
        }
    }

    [TestMethod]
    public async Task UpdateChecker_HandlesCurrentAvailableInvalidHostAndOversizedManifest()
    {
        var installed = new Version(0, 1, 1);

        // 1. Current
        using (var checkerCurrent = new UpdateChecker(new FakeHttpMessageHandler("""{"version":"0.1.1","url":"https://devbox.ambysto.com/download"}""")))
        {
            var res = await checkerCurrent.CheckAsync(installed, CancellationToken.None);
            Assert.AreEqual(UpdateState.Current, res.State);
        }

        // 2. Available on https://devbox.ambysto.com
        using (var checkerAvail = new UpdateChecker(new FakeHttpMessageHandler("""{"version":"0.2.0","url":"https://devbox.ambysto.com/download"}""")))
        {
            var res = await checkerAvail.CheckAsync(installed, CancellationToken.None);
            Assert.AreEqual(UpdateState.Available, res.State);
            Assert.AreEqual(new Version(0, 2, 0), res.Version);
        }

        // 3. Rejects non-HTTPS download URL
        using (var checkerHttp = new UpdateChecker(new FakeHttpMessageHandler("""{"version":"0.2.0","url":"http://devbox.ambysto.com/download"}""")))
        {
            var res = await checkerHttp.CheckAsync(installed, CancellationToken.None);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        // 4. Rejects untrusted domain
        using (var checkerEvil = new UpdateChecker(new FakeHttpMessageHandler("""{"version":"0.2.0","url":"https://evil.example.com/download"}""")))
        {
            var res = await checkerEvil.CheckAsync(installed, CancellationToken.None);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }

        // 5. Rejects oversized manifest (> 16 KiB)
        var oversized = new string(' ', UpdateChecker.MaxManifestBytes + 1024);
        using (var checkerLarge = new UpdateChecker(new FakeHttpMessageHandler(oversized)))
        {
            var res = await checkerLarge.CheckAsync(installed, CancellationToken.None);
            Assert.AreEqual(UpdateState.Failed, res.State);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string ReadConfigProductId() => DevBoxLicenseConfig.ProductId;

    internal static bool TryCreateDirectoryJunction(string junctionPath, string targetPath)
    {
        try
        {
            var psi = new ProcessStartInfo("cmd.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("/c");
            psi.ArgumentList.Add("mklink");
            psi.ArgumentList.Add("/J");
            psi.ArgumentList.Add(junctionPath);
            psi.ArgumentList.Add(targetPath);

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            proc.WaitForExit(5000);
            return proc.ExitCode == 0 && Directory.Exists(junctionPath);
        }
        catch
        {
            return false;
        }
    }

    internal static void TryDeleteDirectoryTree(string path)
    {
        try
        {
            if (!Directory.Exists(path))
            {
                return;
            }

            foreach (var subDir in Directory.GetDirectories(path))
            {
                var attrs = File.GetAttributes(subDir);
                if ((attrs & FileAttributes.ReparsePoint) != 0)
                {
                    Directory.Delete(subDir, recursive: false);
                }
            }

            Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }

    private static void AssertThrows<TException>(Action action)
        where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            return;
        }

        Assert.Fail($"Expected exception of type {typeof(TException).Name} was not thrown.");
    }

    private sealed class FakeLicenseCheck : ILicenseCheck
    {
        public LicenseCheckResult Verify(string keyText)
        {
            if (string.Equals(keyText.Trim(), "VALID-DEVBOX-KEY", StringComparison.Ordinal))
            {
                return new LicenseCheckResult(
                    new LicenseFacts("Alice Dev", new HashSet<string>(StringComparer.Ordinal) { "devbox" }),
                    null);
            }

            if (string.Equals(keyText.Trim(), "WRONG-PRODUCT-KEY", StringComparison.Ordinal))
            {
                return new LicenseCheckResult(
                    new LicenseFacts("Alice Dev", new HashSet<string>(StringComparer.Ordinal) { "optimer" }),
                    "Key does not include devbox.");
            }

            return new LicenseCheckResult(null, "Invalid license key.");
        }
    }

    private sealed class FakeHttpMessageHandler : HttpMessageHandler
    {
        private readonly string _body;

        public FakeHttpMessageHandler(string body)
        {
            _body = body;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json")
            };
            return Task.FromResult(response);
        }
    }
}
