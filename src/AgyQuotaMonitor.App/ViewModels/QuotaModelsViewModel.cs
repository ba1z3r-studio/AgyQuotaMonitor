using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Runtime.CompilerServices;
using AgyQuotaMonitor.Core.Formatting;
using AgyQuotaMonitor.Core.Models;

namespace AgyQuotaMonitor.App.ViewModels;

internal sealed class QuotaBucketViewModel : INotifyPropertyChanged
{
    private readonly QuotaBucket _bucket;
    private string _resetCountdownText;

    public QuotaBucketViewModel(QuotaBucket bucket, DateTimeOffset nowUtc)
    {
        _bucket = bucket;
        _resetCountdownText = QuotaFormatter.FormatResetCountdown(
            bucket.ResetTimeUtc,
            bucket.RemainingFraction,
            nowUtc,
            TimeZoneInfo.Local);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string WindowLabel => _bucket.WindowLabel;
    public int RemainingPercent => _bucket.RemainingPercent;
    public string RemainingPercentText => $"{_bucket.RemainingPercent}%";
    public double RemainingFraction => Math.Clamp(_bucket.RemainingFraction, 0.0, 1.0);
    public QuotaHealthStatus HealthStatus => _bucket.HealthStatus;
    public string StatusLabel => QuotaFormatter.FormatStatusLabel(_bucket.HealthStatus);
    public string AccessibleSummary => $"{WindowLabel}: {RemainingPercentText}, {StatusLabel}. {ResetCountdownText}";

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

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed class QuotaGroupViewModel
{
    public QuotaGroupViewModel(QuotaGroup group, DateTimeOffset nowUtc)
    {
        Name = group.Name;
        ModelsCaption = FormatModelsCaption(group.Description);
        HasModelsCaption = !string.IsNullOrWhiteSpace(ModelsCaption);
        Buckets = group.Buckets.Select(b => new QuotaBucketViewModel(b, nowUtc)).ToList();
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
