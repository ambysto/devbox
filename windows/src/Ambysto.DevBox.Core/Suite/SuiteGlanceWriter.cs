using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using Ambysto.Kit.Safety;

namespace Ambysto.DevBox.Core.Suite;

public sealed record DevBoxCounts(
    int ListeningServers,
    int OpenToNetwork,
    int? RunningContainers,
    int BusyAgents,
    bool HasRunawayAgent,
    bool HasUnseenProAlert);

public sealed record SuiteGlanceMetric(
    string Id,
    string Label,
    int Value,
    string Level);

public sealed record SuiteGlanceRecord(
    string AppId,
    DateTimeOffset UpdatedAtUtc,
    string Level,
    IReadOnlyList<SuiteGlanceMetric> Metrics);

public sealed class SuiteGlanceWriter
{
    public const string AppId = "devbox";
    public static readonly TimeSpan WatchdogTimeout = TimeSpan.FromSeconds(150);

    private readonly string _suiteFolderPath;
    private readonly string _glancesDirPath;

    public SuiteGlanceWriter(string suiteFolderPath)
    {
        if (string.IsNullOrWhiteSpace(suiteFolderPath))
        {
            throw new ArgumentException("Suite folder path is required.", nameof(suiteFolderPath));
        }

        _suiteFolderPath = suiteFolderPath;
        _glancesDirPath = Path.Combine(suiteFolderPath, "glances");
        GlanceFilePath = Path.Combine(_glancesDirPath, "devbox.json");
    }

    public string GlanceFilePath { get; }

    public static SuiteGlanceRecord BuildRecord(
        DevBoxCounts counts,
        DateTimeOffset lastRefreshUtc,
        DateTimeOffset nowUtc)
    {
        if (counts is null)
        {
            throw new ArgumentNullException(nameof(counts));
        }

        var level = counts.HasRunawayAgent
            ? "alert"
            : counts.HasUnseenProAlert
                ? "notice"
                : "ok";

        if ((nowUtc - lastRefreshUtc) >= WatchdogTimeout)
        {
            return new SuiteGlanceRecord(AppId, nowUtc, level, Array.Empty<SuiteGlanceMetric>());
        }

        var metrics = new List<SuiteGlanceMetric>(4)
        {
            new("servers", "Servers", Math.Max(0, counts.ListeningServers), "ok"),
            new("exposed", "Open to network", Math.Max(0, counts.OpenToNetwork), "ok")
        };

        if (counts.RunningContainers is int containers)
        {
            metrics.Add(new SuiteGlanceMetric("containers", "Containers", Math.Max(0, containers), "ok"));
        }

        metrics.Add(new SuiteGlanceMetric(
            "agents",
            "Agents busy",
            Math.Max(0, counts.BusyAgents),
            counts.HasRunawayAgent ? "alert" : "ok"));

        return new SuiteGlanceRecord(AppId, nowUtc, level, metrics);
    }

    public void Publish(
        DevBoxCounts counts,
        DateTimeOffset lastRefreshUtc,
        DateTimeOffset nowUtc)
    {
        var record = BuildRecord(counts, lastRefreshUtc, nowUtc);

        Directory.CreateDirectory(_suiteFolderPath);
        if (IsReparseOrUnsafe(_suiteFolderPath))
        {
            return;
        }

        Directory.CreateDirectory(_glancesDirPath);
        if (IsReparseOrUnsafe(_glancesDirPath))
        {
            return;
        }

        if (File.Exists(GlanceFilePath) && IsReparseOrUnsafe(GlanceFilePath))
        {
            return;
        }

        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            writer.WriteString("appId", record.AppId);
            writer.WriteString("updatedAt", record.UpdatedAtUtc.ToString("O"));
            writer.WriteString("level", record.Level);
            writer.WriteStartArray("metrics");
            foreach (var m in record.Metrics)
            {
                writer.WriteStartObject();
                writer.WriteString("id", m.Id);
                writer.WriteString("label", m.Label);
                writer.WriteNumber("value", m.Value);
                writer.WriteString("level", m.Level);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        var tmpPath = GlanceFilePath + ".tmp";
        File.WriteAllText(tmpPath, Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
        File.Move(tmpPath, GlanceFilePath, overwrite: true);
    }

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
}
