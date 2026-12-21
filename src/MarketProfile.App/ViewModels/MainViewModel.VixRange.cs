using System.Globalization;
using System.Windows.Threading;
using MarketProfile.App.Settings;
using MarketProfile.Core;
using MarketProfile.DataFeed.IB;

namespace MarketProfile.App.ViewModels;

/// <summary>
/// Pasek oczekiwanego ruchu dziennego VIX/16 na wykresie TPO: VIX na żywo z IB (osobne połączenie, Client ID + 9),
/// a bez notowań (przed sesją, w symulacji, bez połączenia) – ostatnie zamknięcie świecy VIX z bazy.
/// Położenie paska (przeciąganie myszą) zapisywane w ustawieniach: odległość od prawej krawędzi i cena dla instrumentu.
/// </summary>
public sealed partial class MainViewModel
{
    private static readonly TimeSpan VixLiveFreshFor = TimeSpan.FromMinutes(2);

    private VixLiveFeed? _vixFeed;
    private DispatcherTimer? _vixTimer;
    private decimal? _vixValue;
    private string _vixSourceText = string.Empty;
    private DateTimeOffset _vixLiveAt = DateTimeOffset.MinValue;
    private int _vixGeneration;

    /// <summary>Wygląd i położenie paska VIX/16 dla wykresu (null – wyłączony w ustawieniach).</summary>
    public VixRangeStyle? VixRangeStyle => _settings.VixRange.Enabled ? _settings.VixRange : null;

    /// <summary>Przełącznik paska VIX/16 (panel narzędzi nad wykresem i Ustawienia) – zapamiętywany.</summary>
    public bool ShowVixRange
    {
        get => _settings.VixRange.Enabled;
        set
        {
            if (value != _settings.VixRange.Enabled)
            {
                _settings = _settings with { VixRange = _settings.VixRange with { Enabled = value } };
                SettingsStore.Save(_settings);
                OnVixRangeSettingsChanged();
            }
        }
    }

    /// <summary>Bieżąca wartość VIX (null – brak danych).</summary>
    public decimal? VixValue
    {
        get => _vixValue;
        private set => SetProperty(ref _vixValue, value);
    }

    /// <summary>Źródło wartości VIX w opisie paska („na żywo” albo czas zamknięcia świecy z bazy).</summary>
    public string VixSourceText
    {
        get => _vixSourceText;
        private set => SetProperty(ref _vixSourceText, value);
    }

    /// <summary>Zapamiętana cena dolnego końca paska dla bieżącego instrumentu (null – na bieżącej cenie).</summary>
    public decimal? VixRangePrice =>
        _settings.VixRange.Prices.TryGetValue(_settings.InstrumentSymbol, out var price) ? price : null;

    /// <summary>Pasek przesunięty myszą na wykresie – zapis położenia (cena null – powrót na bieżącą cenę).</summary>
    public void MoveVixRange(double offsetX, decimal? price)
    {
        var prices = new Dictionary<string, decimal>(_settings.VixRange.Prices);
        if (price is { } p)
        {
            prices[_settings.InstrumentSymbol] = p;
        }
        else
        {
            prices.Remove(_settings.InstrumentSymbol);
        }

        _settings = _settings with { VixRange = _settings.VixRange with { OffsetX = Math.Max(0, offsetX), Prices = prices } };
        SettingsStore.Save(_settings);
        OnPropertyChanged(nameof(VixRangeStyle));
        OnPropertyChanged(nameof(VixRangePrice));
    }

    /// <summary>Start zegara odświeżania wartości z bazy (przy tworzeniu modelu widoku).</summary>
    private void InitializeVixRange()
    {
        _vixTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _vixTimer.Tick += (_, _) => RefreshVixFromStore();
        _vixTimer.Start();
        RefreshVixFromStore();
    }

    /// <summary>Po zmianie ustawień: wygląd, położenie dla instrumentu, połączenie włączone / wyłączone.</summary>
    private void OnVixRangeSettingsChanged()
    {
        OnPropertyChanged(nameof(ShowVixRange));
        OnPropertyChanged(nameof(VixRangeStyle));
        OnPropertyChanged(nameof(VixRangePrice));
        if (!_settings.VixRange.Enabled)
        {
            RunSafely(StopVixLiveAsync(), "VIX/16 – zatrzymanie połączenia");
        }
        else if (_vixFeed is null && IsRunning && !IsSimulationMode && _settings.UsesInteractiveBrokers)
        {
            RunSafely(StartVixLiveAsync(), "VIX/16 – połączenie na żywo");
        }

        RefreshVixFromStore();
    }

    /// <summary>Po połączeniu głównego źródła IB – notowania VIX na żywo (gdy pasek włączony).</summary>
    private async Task StartVixLiveAsync()
    {
        await StopVixLiveAsync();
        if (!_settings.VixRange.Enabled || !_settings.UsesInteractiveBrokers || VixLiveFeed.VixInstrument is not { } vix)
        {
            return;
        }

        var generation = _vixGeneration;
        var feed = new VixLiveFeed(_settings.ToIbSettings(), vix);
        feed.VixTick += value => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (generation == _vixGeneration && !IsSimulationMode)
            {
                _vixLiveAt = DateTimeOffset.UtcNow;
                VixValue = value;
                VixSourceText = "na żywo";
            }
        });
        _vixFeed = feed;
        AppLog.Info("VIX/16", $"notowania VIX na żywo (Client ID {_settings.ToIbSettings().ClientId + VixLiveFeed.ClientIdOffset})");
        await feed.StartAsync();
    }

    private async Task StopVixLiveAsync()
    {
        _vixGeneration++;
        _vixLiveAt = DateTimeOffset.MinValue;
        if (_vixFeed is { } feed)
        {
            _vixFeed = null;
            await feed.DisposeAsync();
        }
    }

    /// <summary>
    /// Wartość z bazy, gdy brak świeżych notowań na żywo: ostatnie zamknięcie świecy VIX 30 min (albo dziennej) nie
    /// późniejsze niż „teraz” (w symulacji – czas symulacji).
    /// </summary>
    private void RefreshVixFromStore()
    {
        if (!_settings.VixRange.Enabled)
        {
            return;
        }

        var live = !IsSimulationMode && DateTimeOffset.UtcNow - _vixLiveAt < VixLiveFreshFor;
        if (live)
        {
            return;
        }

        var now = IsSimulationMode ? CalendarNow : DateTimeOffset.UtcNow;
        var generation = _vixGeneration;
        RunSafely(Task.Run(() => ReadVixClose(now)).ContinueWith(task =>
        {
            if (task.Result is not { } result || generation != _vixGeneration ||
                !IsSimulationMode && DateTimeOffset.UtcNow - _vixLiveAt < VixLiveFreshFor)
            {
                return;
            }

            VixValue = result.Value;
            VixSourceText = result.Label;
        }, TaskScheduler.FromCurrentSynchronizationContext()), "VIX/16 – odczyt z bazy");
    }

    private (decimal Value, string Label)? ReadVixClose(DateTimeOffset now)
    {
        var store = GetStore();
        var from = now.AddDays(-10);
        var bars = store.ReadOhlcBars("VIX", BarInterval.Minutes30, from);
        for (var i = bars.Count - 1; i >= 0; i--)
        {
            var closeAt = bars[i].Time.AddMinutes(30);
            if (closeAt <= now && bars[i].Close > 0)
            {
                return (bars[i].Close, $"zamkn. {closeAt.ToLocalTime().ToString("dd.MM HH:mm", CultureInfo.CurrentCulture)}");
            }
        }

        var days = store.ReadOhlcBars("VIX", BarInterval.Day, from);
        for (var i = days.Count - 1; i >= 0; i--)
        {
            if (days[i].Time.AddDays(1) <= now && days[i].Close > 0)
            {
                return (days[i].Close, $"zamkn. {days[i].Time.UtcDateTime.ToString("dd.MM", CultureInfo.CurrentCulture)}");
            }
        }

        return null;
    }
}
