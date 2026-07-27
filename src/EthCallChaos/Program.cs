using EthCallChaos.Api;
using EthCallChaos.Chaos;
using EthCallChaos.Chaos.Crossover;
using EthCallChaos.Chaos.Mutators;
using EthCallChaos.Chaos.Searcher;
using EthCallChaos.Chaos.Seeds;
using EthCallChaos.Database;
using EthCallChaos.Models;
using EthCallChaos.Rpc;
using EthCallChaos.Workers;
using Serilog;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.Host.UseSerilog((context, services, configuration) => configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services));

    var connectionString = builder.Configuration.GetConnectionString("Sqlite")
                           ?? "Data Source=ethcallchaos.db";

    DbInitializer.Initialize(connectionString);

    builder.Services.AddSingleton(new DbWriter(connectionString));
    builder.Services.AddSingleton(new DbReader(connectionString));

    var nodeUrl = builder.Configuration["Rpc:NodeUrl"] ?? "http://38.154.254.162:8545";
    var timeoutSeconds = builder.Configuration.GetValue("Rpc:TimeoutSeconds", 30);

    // Bound every test case's gas to the target's eth_call cap (default = standard geth/reth
    // rpc.gascap) so evolved calls stay executable and comparable across clients.
    TestCase.MaxGasLimit = builder.Configuration.GetValue("Rpc:MaxGasLimit", 50_000_000L);

    builder.Services.AddHttpClient<EthCallClient>(client =>
    {
        client.BaseAddress = new Uri(nodeUrl);
        client.Timeout = TimeSpan.FromSeconds(timeoutSeconds);
    });

    builder.Services.AddHttpClient("NodeHealth", client =>
    {
        client.BaseAddress = new Uri(nodeUrl);
        client.Timeout = TimeSpan.FromSeconds(10);
    });

    builder.Services.AddHttpClient("Searcher", client =>
    {
        client.BaseAddress = new Uri(nodeUrl);
        client.Timeout = TimeSpan.FromSeconds(3);
    });

    var maxConcurrent = builder.Configuration.GetValue("Rpc:MaxParallelCalls", 8);
    var maxPerSecond = builder.Configuration.GetValue("Rpc:MaxCallsPerSecond", 50);
    builder.Services.AddSingleton(sp =>
        new RpcThrottler(sp.GetRequiredService<ILogger<RpcThrottler>>(), maxConcurrent, maxPerSecond));

    builder.Services.AddSingleton(sp => new SeedGenerator(sp.GetRequiredService<DbReader>()));
    builder.Services.AddSingleton<FitnessEvaluator>();

    builder.Services.AddSingleton<IMutator, CalldataMutator>();
    builder.Services.AddSingleton<IMutator, ArgumentMutator>();
    builder.Services.AddSingleton<IMutator, FunctionSwapMutator>();
    builder.Services.AddSingleton<IMutator, ContractSwapMutator>();
    builder.Services.AddSingleton<IMutator, BlockNumberMutator>();
    builder.Services.AddSingleton<IMutator, GasLimitMutator>();
    builder.Services.AddSingleton<IMutator, MulticallMutator>();

    builder.Services.AddSingleton<ICrossover, SinglePointCrossover>();
    builder.Services.AddSingleton<ICrossover, UniformCrossover>();

    builder.Services.AddSingleton(sp =>
    {
        var mutators = sp.GetServices<IMutator>().ToList();
        var crossovers = sp.GetServices<ICrossover>().ToList();
        var logger = sp.GetRequiredService<ILogger<GeneticAlgorithm>>();

        var config = new GeneticAlgorithmConfig
        {
            PopulationSize = builder.Configuration.GetValue("Evolution:PopulationSize", 200),
            EliteCount = builder.Configuration.GetValue("Evolution:EliteCount", 10),
            TournamentSize = builder.Configuration.GetValue("Evolution:TournamentSize", 5),
            CrossoverRate = builder.Configuration.GetValue("Evolution:CrossoverRate", 0.7),
            MutationRate = builder.Configuration.GetValue("Evolution:MutationRate", 0.95),
            ImmigrationRate = builder.Configuration.GetValue("Evolution:ImmigrationRate", 0.05),
            StagnationGenerations = builder.Configuration.GetValue("Evolution:StagnationGenerations", 20),
            DiversityThreshold = builder.Configuration.GetValue("Evolution:DiversityThreshold", 0.3)
        };

        var ga = new GeneticAlgorithm(mutators, crossovers, logger, config);

        var weights = builder.Configuration.GetSection("Evolution:MutationWeights")
            .GetChildren()
            .ToDictionary(x => x.Key, x => int.Parse(x.Value ?? "10"));

        foreach (var (name, weight) in weights)
            ga.MutationWeights[name] = weight;

        return ga;
    });

    builder.Services.AddSingleton(sp =>
    {
        var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
        var httpClient = httpClientFactory.CreateClient("NodeHealth");
        var logger = sp.GetRequiredService<ILogger<NodeHealthMonitor>>();
        return new NodeHealthMonitor(httpClient, logger);
    });
    builder.Services.AddHostedService(sp => sp.GetRequiredService<NodeHealthMonitor>());

    builder.Services.AddHostedService(sp =>
    {
        var httpClientFactory = sp.GetRequiredService<IHttpClientFactory>();
        var httpClient = httpClientFactory.CreateClient("Searcher");
        return new SearcherWorker(
            httpClient,
            sp.GetRequiredService<ILogger<SearcherWorker>>(),
            sp.GetRequiredService<DbWriter>(),
            sp.GetRequiredService<DbReader>());
    });
    builder.Services.AddHostedService<EvolutionWorker>();
    builder.Services.AddHostedService<ValidationWorker>();
    builder.Services.AddHostedService<RetentionWorker>();
    // No-op unless Generate:Enabled — bounds a headless run (CI corpus production).
    builder.Services.AddHostedService<GenerateController>();

    var app = builder.Build();

    app.UseSerilogRequestLogging();
    app.UseStaticFiles();

    app.MapLeaderboardEndpoints();
    app.MapGenerationEndpoints();
    app.MapStatsEndpoints();
    app.MapTestCaseEndpoints();

    app.MapFallbackToFile("index.html");

    Log.Information("EthCallChaos starting. Node: {NodeUrl}, DB: {ConnectionString}", nodeUrl, connectionString);

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
