using DamianH.HubSpot.MockServer.Objects;

namespace DamianH.HubSpot.MockServer.Repositories.Currency;

internal class CurrencyRepository
{
    private readonly Lock _lock = new();
    private readonly TimeProvider _timeProvider;
    private CompanyCurrency _companyCurrency;
    private readonly Dictionary<string, Currency> _currencies = new();
    private readonly Dictionary<string, ExchangeRate> _exchangeRates = new();
    private int _exchangeRateIdCounter = 1;

    public CurrencyRepository(TimeProvider timeProvider)
    {
        _timeProvider = timeProvider;

        _companyCurrency = new CompanyCurrency
        {
            CurrencyCode = "USD",
            UpdatedAt = _timeProvider.GetUtcNow()
        };

        InitializeDefaultCurrencies();
        InitializeDefaultExchangeRates();
    }

    private void InitializeDefaultCurrencies()
    {
        var now = _timeProvider.GetUtcNow();
        var currencies = new[]
        {
            new Currency { CurrencyCode = "USD", DisplayName = "US Dollar", Symbol = "$", IsVisible = true, CreatedAt = now, UpdatedAt = now },
            new Currency { CurrencyCode = "EUR", DisplayName = "Euro", Symbol = "€", IsVisible = true, CreatedAt = now, UpdatedAt = now },
            new Currency { CurrencyCode = "GBP", DisplayName = "British Pound", Symbol = "£", IsVisible = true, CreatedAt = now, UpdatedAt = now },
            new Currency { CurrencyCode = "JPY", DisplayName = "Japanese Yen", Symbol = "¥", IsVisible = false, CreatedAt = now, UpdatedAt = now },
            new Currency { CurrencyCode = "CAD", DisplayName = "Canadian Dollar", Symbol = "C$", IsVisible = true, CreatedAt = now, UpdatedAt = now },
        };

        foreach (var currency in currencies)
        {
            _currencies[currency.CurrencyCode] = currency;
        }
    }

    private void InitializeDefaultExchangeRates()
    {
        AddExchangeRateLocked("USD", "EUR", 0.85m);
        AddExchangeRateLocked("USD", "GBP", 0.73m);
        AddExchangeRateLocked("USD", "JPY", 110.0m);
        AddExchangeRateLocked("USD", "CAD", 1.25m);
    }

    public CompanyCurrency GetCompanyCurrency()
    {
        lock (_lock)
        {
            return _companyCurrency;
        }
    }

    public void UpdateCompanyCurrency(string currencyCode)
    {
        lock (_lock)
        {
            _companyCurrency = new CompanyCurrency
            {
                CurrencyCode = currencyCode,
                UpdatedAt = _timeProvider.GetUtcNow()
            };
        }
    }

    public List<Currency> GetSupportedCurrencyCodes()
    {
        lock (_lock)
        {
            return _currencies.Values.ToList();
        }
    }

    public void AddCurrency(Currency currency)
    {
        lock (_lock)
        {
            var now = _timeProvider.GetUtcNow();
            currency.CreatedAt = now;
            currency.UpdatedAt = now;
            _currencies[currency.CurrencyCode] = currency;
        }
    }

    public void UpdateCurrencyVisibility(string currencyCode, bool isVisible)
    {
        lock (_lock)
        {
            if (_currencies.TryGetValue(currencyCode, out var currency))
            {
                currency.IsVisible = isVisible;
                currency.UpdatedAt = _timeProvider.GetUtcNow();
            }
        }
    }

    public List<ExchangeRate> GetExchangeRates(int? limit = null, string? after = null)
    {
        lock (_lock)
        {
            var query = _exchangeRates.Values.AsEnumerable();

            if (!string.IsNullOrEmpty(after))
            {
                query = query.Where(er => string.Compare(er.Id, after) > 0);
            }

            if (limit.HasValue)
            {
                query = query.Take(limit.Value);
            }

            return query.OrderBy(er => er.Id).ToList();
        }
    }

    public ExchangeRate? GetExchangeRate(string id)
    {
        lock (_lock)
        {
            return _exchangeRates.GetValueOrDefault(id);
        }
    }

    public List<ExchangeRate> GetExchangeRatesByIds(List<string> ids)
    {
        lock (_lock)
        {
            return ids
                .Select(id => _exchangeRates.GetValueOrDefault(id))
                .Where(er => er != null)
                .Cast<ExchangeRate>()
                .ToList();
        }
    }

    public ExchangeRate CreateExchangeRate(string fromCurrencyCode, string toCurrencyCode, decimal rate)
    {
        lock (_lock)
        {
            return AddExchangeRateLocked(fromCurrencyCode, toCurrencyCode, rate);
        }
    }

    private ExchangeRate AddExchangeRateLocked(string fromCurrencyCode, string toCurrencyCode, decimal rate)
    {
        var now = _timeProvider.GetUtcNow();
        var exchangeRate = new ExchangeRate
        {
            Id = (_exchangeRateIdCounter++).ToString(),
            FromCurrencyCode = fromCurrencyCode,
            ToCurrencyCode = toCurrencyCode,
            ExchangeRateValue = rate,
            EffectiveDate = now,
            CreatedAt = now,
            UpdatedAt = now
        };

        _exchangeRates[exchangeRate.Id] = exchangeRate;
        return exchangeRate;
    }

    public void UpdateExchangeRate(string id, decimal newRate)
    {
        lock (_lock)
        {
            if (_exchangeRates.TryGetValue(id, out var exchangeRate))
            {
                exchangeRate.ExchangeRateValue = newRate;
                exchangeRate.UpdatedAt = _timeProvider.GetUtcNow();
            }
        }
    }

    public void DeleteExchangeRate(string id)
    {
        lock (_lock)
        {
            _exchangeRates.Remove(id);
        }
    }

    public List<ExchangeRate> GetCurrentExchangeRates()
    {
        lock (_lock)
        {
            return _exchangeRates.Values
                .OrderByDescending(er => er.EffectiveDate)
                .ToList();
        }
    }
}
