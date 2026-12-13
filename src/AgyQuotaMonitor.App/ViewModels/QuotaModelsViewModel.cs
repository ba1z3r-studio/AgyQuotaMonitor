using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using AgyQuotaMonitor.Core.Analytics;
using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.App.ViewModels;

internal sealed class QuotaBucketViewModel : INotifyPropertyChanged
{
    private const double SparklineWidth = 52.0;
    private const double SparklineHeight = 14.0;

    private readonly QuotaBucket _bucket;
    private readonly UsageDisplayMode _displayMode;
    private string _resetCountdownText;

    public QuotaBucketViewModel(
        QuotaBucket bucket,
        DateTimeOffset nowUtc,
        UsageDisplayMode displayMode,
        QuotaPaceAnalysis paceAnalysis)
    {
        _bucket = bucket;
        _displayMode = displayMode;
        _resetCountdownText = QuotaFormatter.FormatResetCountdown(
            bucket.ResetTimeUtc,
            bucket.RemainingFraction,
            nowUtc,
            TimeZoneInfo.Local);

        PaceStatus = paceAnalysis.Status;
        PaceText = paceAnalysis.SummaryText ?? string.Empty;
        HasPaceText = !string.IsNullOrWhiteSpace(PaceText);
        SparklinePoints = BuildSparklinePoints(paceAnalysis.SparklineValues);
        HasSparkline = SparklinePoints.Count >= 2;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string WindowLabel => _bucket.WindowLabel;
    public int RemainingPercent => _bucket.RemainingPercent;
    public string RemainingPercentText => $"{_bucket.RemainingPercent}%";
    public string DisplayPercentText => _displayMode == UsageDisplayMode.Used
        ? $"{_bucket.UsedPercent}% used"
        : $"{_bucket.RemainingPercent}%";
    public double RemainingFraction => Math.Clamp(_bucket.RemainingFraction, 0.0, 1.0);
    public double BarFillFraction => _displayMode == UsageDisplayMode.Used
        ? _bucket.UsedFraction
        : RemainingFraction;
    public QuotaHealthStatus HealthStatus => _bucket.HealthStatus;
    public string StatusLabel => QuotaFormatter.FormatStatusLabel(_bucket.HealthStatus);
    public QuotaPaceStatus PaceStatus { get; }
    public string PaceText { get; }
    public bool HasPaceText { get; }
    public PointCollection SparklinePoints { get; }
    public bool HasSparkline { get; }

    public string AccessibleSummary => HasPaceText
        ? $"{WindowLabel}: {DisplayPercentText}, {StatusLabel}. {ResetCountdownText}. {PaceText}"
        : $"{WindowLabel}: {DisplayPercentText}, {StatusLabel}. {ResetCountdownText}";

    public string ResetCountdownText
    {
        get => _resetCountdownText;
        private set
        {
            if (_resetCountdownText != value)
            {
                _resetCountdownText = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(AccessibleSummary));
            }
        }
    }

    public void RefreshCountdown(DateTimeOffset nowUtc)
    {
        ResetCountdownText = QuotaFormatter.FormatResetCountdown(
            _bucket.ResetTimeUtc,
            _bucket.RemainingFraction,
            nowUtc,
            TimeZoneInfo.Local);
    }

    private static PointCollection BuildSparklinePoints(IReadOnlyList<double> values)
    {
        var points = new PointCollection();
        if (values.Count < 2)
        {
            return points;
        }

        const double padY = 1.5;
        var usableH = SparklineHeight - (padY * 2.0);
        for (var i = 0; i < values.Count; i++)
        {
            var x = (i / (double)(values.Count - 1)) * SparklineWidth;
            var clamped = Math.Clamp(values[i], 0.0, 1.0);
            var y = padY + ((1.0 - clamped) * usableH);
            points.Add(new Point(x, y));
        }

        return points;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class QuotaGroupViewModel
{
    public QuotaGroupViewModel(
        QuotaGroup group,
        DateTimeOffset nowUtc,
        UsageDisplayMode displayMode,
        Func<string, IReadOnlyList<QuotaHistoryPoint>> historyLookup)
    {
        Name = group.Name;
        ModelsCaption = FormatModelsCaption(group.Description);
        HasModelsCaption = !string.IsNullOrWhiteSpace(ModelsCaption);
        Buckets = group.Buckets
            .Select(b =>
            {
                var history = historyLookup(b.Id);
                var analysis = QuotaAnalytics.AnalyzeBucket(b, history, nowUtc);
                return new QuotaBucketViewModel(b, nowUtc, displayMode, analysis);
            })
            .ToList();
    }

    public string Name { get; }
    public string? ModelsCaption { get; }
    public bool HasModelsCaption { get; }
    public IReadOnlyList<QuotaBucketViewModel> Buckets { get; }

    public void RefreshCountdowns(DateTimeOffset nowUtc)
    {
        foreach (var bucket in Buckets)
        {
            bucket.RefreshCountdown(nowUtc);
        }
    }

    private static string? FormatModelsCaption(string? description)
    {
        if (string.IsNullOrWhiteSpace(description))
        {
            return null;
        }

        const string prefix = "Models within this group:";
        var cleaned = description.Trim();
        if (cleaned.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[prefix.Length..].Trim();
        }

        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }
}
