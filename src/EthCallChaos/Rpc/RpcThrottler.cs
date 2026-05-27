using System.Diagnostics;

namespace EthCallChaos.Rpc;

public sealed class RpcThrottler : IDisposable
{
    private readonly ILogger _logger;
    private readonly int _maxConcurrent;
    private readonly int _maxPerSecond;
    private readonly SemaphoreSlim _concurrencySemaphore;

    // Token bucket state
    private readonly object _bucketLock = new();
    private double _availableTokens;
    private long _lastRefillTimestamp;
    private readonly double _maxBurst;

    // Circuit breaker state
    private readonly object _circuitLock = new();
    private int _consecutiveErrors;
    private const int CircuitBreakerThreshold = 10;
    private static readonly TimeSpan CircuitBreakerCooldown = TimeSpan.FromSeconds(15);
    private DateTime _circuitOpenedAt = DateTime.MinValue;
    private bool _circuitOpen;

    // Validation mode
    private volatile bool _isValidating;
    private const int ValidatingMaxConcurrent = 2;

    public bool IsValidating
    {
        get => _isValidating;
        set
        {
            _isValidating = value;
            _logger.LogInformation(
                "Throttler validation mode {State}, effective concurrency: {Concurrency}",
                value ? "enabled" : "disabled",
                EffectiveMaxConcurrent);
        }
    }

    public int EffectiveMaxConcurrent =>
        _isValidating ? Math.Min(ValidatingMaxConcurrent, _maxConcurrent) : _maxConcurrent;

    public RpcThrottler(ILogger<RpcThrottler> logger, int maxConcurrent, int maxPerSecond)
    {
        _logger = logger;
        _maxConcurrent = maxConcurrent;
        _maxPerSecond = maxPerSecond;
        _concurrencySemaphore = new SemaphoreSlim(maxConcurrent, maxConcurrent);

        _maxBurst = Math.Max(maxPerSecond, 1);
        _availableTokens = _maxBurst;
        _lastRefillTimestamp = Stopwatch.GetTimestamp();
    }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        CheckCircuitBreaker();
        await AcquireTokenAsync(ct);

        var effectiveConcurrent = EffectiveMaxConcurrent;
        var semaphoreCount = _concurrencySemaphore.CurrentCount;

        // When validating, we need to ensure we don't exceed the reduced concurrency.
        // We use the semaphore but may need to wait until enough slots free up.
        if (_isValidating && (_maxConcurrent - semaphoreCount) >= effectiveConcurrent)
        {
            // Too many concurrent requests for validation mode, wait for some to finish
            await _concurrencySemaphore.WaitAsync(ct);
            try
            {
                // Re-check: we now hold a slot. If still too many in flight, release and retry.
                while (_isValidating && (_maxConcurrent - _concurrencySemaphore.CurrentCount) > effectiveConcurrent)
                {
                    _concurrencySemaphore.Release();
                    await Task.Delay(10, ct);
                    await _concurrencySemaphore.WaitAsync(ct);
                }

                return await ExecuteWithCircuitBreaker(action, ct);
            }
            finally
            {
                _concurrencySemaphore.Release();
            }
        }

        await _concurrencySemaphore.WaitAsync(ct);
        try
        {
            return await ExecuteWithCircuitBreaker(action, ct);
        }
        finally
        {
            _concurrencySemaphore.Release();
        }
    }

    private async Task<T> ExecuteWithCircuitBreaker<T>(Func<CancellationToken, Task<T>> action, CancellationToken ct)
    {
        try
        {
            var result = await action(ct);
            RecordSuccess();
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            RecordFailure();
            throw;
        }
    }

    private void CheckCircuitBreaker()
    {
        lock (_circuitLock)
        {
            if (!_circuitOpen)
                return;

            if (DateTime.UtcNow - _circuitOpenedAt >= CircuitBreakerCooldown)
            {
                _circuitOpen = false;
                _consecutiveErrors = 0;
                _logger.LogInformation("Circuit breaker closed after cooldown period");
                return;
            }

            throw new CircuitBreakerOpenException(
                $"Circuit breaker is open ({_consecutiveErrors} consecutive errors). " +
                $"Will retry after {CircuitBreakerCooldown.TotalSeconds:F0}s cooldown.");
        }
    }

    private void RecordSuccess()
    {
        lock (_circuitLock)
        {
            if (_consecutiveErrors > 0)
            {
                _logger.LogDebug(
                    "Request succeeded after {ConsecutiveErrors} consecutive errors",
                    _consecutiveErrors);
            }
            _consecutiveErrors = 0;
            _circuitOpen = false;
        }
    }

    private void RecordFailure()
    {
        lock (_circuitLock)
        {
            _consecutiveErrors++;

            if (_consecutiveErrors >= CircuitBreakerThreshold && !_circuitOpen)
            {
                _circuitOpen = true;
                _circuitOpenedAt = DateTime.UtcNow;
                _logger.LogWarning(
                    "Circuit breaker opened after {Errors} consecutive errors. " +
                    "Cooldown: {CooldownSeconds}s",
                    _consecutiveErrors, CircuitBreakerCooldown.TotalSeconds);
            }
        }
    }

    private async Task AcquireTokenAsync(CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            lock (_bucketLock)
            {
                RefillTokens();

                if (_availableTokens >= 1.0)
                {
                    _availableTokens -= 1.0;
                    return;
                }
            }

            // No tokens available; wait a small interval and retry
            await Task.Delay(5, ct);
        }
    }

    private void RefillTokens()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsedSeconds = (double)(now - _lastRefillTimestamp) / Stopwatch.Frequency;
        _lastRefillTimestamp = now;

        _availableTokens += elapsedSeconds * _maxPerSecond;
        if (_availableTokens > _maxBurst)
            _availableTokens = _maxBurst;
    }

    public void Dispose()
    {
        _concurrencySemaphore.Dispose();
    }
}

public sealed class CircuitBreakerOpenException : Exception
{
    public CircuitBreakerOpenException(string message) : base(message) { }
}
