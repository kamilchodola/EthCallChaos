namespace EthCallChaos.Chaos.Seeds;

public sealed record SeedFunction(string Name, string Selector, string[] ParamTypes);

public sealed record SeedContract(
    string Address,
    string Name,
    string ProtocolFamily,
    SeedFunction[] Functions);

public static class SeedRegistry
{
    public static readonly SeedContract[] Contracts =
    [
        // Uniswap V3 Quoter
        new SeedContract(
            Address: "0xb27308f9F90D607463bb33eA1BeBb41C27CE5AB6",
            Name: "Uniswap V3 Quoter",
            ProtocolFamily: "Uniswap",
            Functions:
            [
                new SeedFunction("quoteExactInputSingle", "0xf7729d43",
                    ["address", "address", "uint24", "uint256", "uint160"])
            ]),

        // Uniswap V3 QuoterV2
        new SeedContract(
            Address: "0x61fFE014bA17989E743c5F6cB21bF9697530B21e",
            Name: "Uniswap V3 QuoterV2",
            ProtocolFamily: "Uniswap",
            Functions:
            [
                new SeedFunction("quoteExactInputSingle", "0xc6a5026a",
                    ["address", "address", "uint256", "uint24", "uint160"])
            ]),

        // Curve 3pool
        new SeedContract(
            Address: "0xbEbc44782C7dB0a1A60Cb6fe97d0b483032FF1C7",
            Name: "Curve 3pool",
            ProtocolFamily: "Curve",
            Functions:
            [
                new SeedFunction("get_dy", "0x5e0d443f",
                    ["int128", "int128", "uint256"]),
                new SeedFunction("get_virtual_price", "0xbb7b8b80",
                    [])
            ]),

        // Curve stETH pool
        new SeedContract(
            Address: "0xDC24316b9AE028F1497c275EB9192a3Ea0f67022",
            Name: "Curve stETH",
            ProtocolFamily: "Curve",
            Functions:
            [
                new SeedFunction("get_dy", "0x5e0d443f",
                    ["int128", "int128", "uint256"])
            ]),

        // Curve tricrypto2
        new SeedContract(
            Address: "0xD51a44d3FaE010294C616388b506AcdA1bfAAE46",
            Name: "Curve tricrypto2",
            ProtocolFamily: "Curve",
            Functions:
            [
                new SeedFunction("get_dy", "0x556d6e9f",
                    ["uint256", "uint256", "uint256"])
            ]),

        // Aave V3 Pool
        new SeedContract(
            Address: "0x87870Bca3F3fD6335C3F4ce8392D69350B4fA4E2",
            Name: "Aave V3 Pool",
            ProtocolFamily: "Aave",
            Functions:
            [
                new SeedFunction("getUserAccountData", "0xbf92857c",
                    ["address"]),
                new SeedFunction("getReserveData", "0x35ea6a75",
                    ["address"])
            ]),

        // Compound Comptroller
        new SeedContract(
            Address: "0x3d9819210A31b4961b30EF54bE2aeD79B9c9Cd3B",
            Name: "Compound Comptroller",
            ProtocolFamily: "Compound",
            Functions:
            [
                new SeedFunction("getAllMarkets", "0xb0772d0b",
                    []),
                new SeedFunction("getAccountLiquidity", "0x5ec88c79",
                    ["address"])
            ]),

        // Balancer V2 Vault
        new SeedContract(
            Address: "0xBA12222222228d8Ba445958a75a0704d566BF2C8",
            Name: "Balancer V2 Vault",
            ProtocolFamily: "Balancer",
            Functions:
            [
                new SeedFunction("getPoolTokens", "0xf94d4668",
                    ["bytes32"])
            ]),

        // MakerDAO sDAI
        new SeedContract(
            Address: "0x83F20F44975D03b1b09e64809B757c47f942BEeA",
            Name: "MakerDAO sDAI",
            ProtocolFamily: "Maker",
            Functions:
            [
                new SeedFunction("convertToAssets", "0x07a2d13a",
                    ["uint256"]),
                new SeedFunction("totalAssets", "0x01e1d114",
                    [])
            ]),

        // Multicall3
        new SeedContract(
            Address: "0xcA11bde05977b3631167028862bE2a173976CA11",
            Name: "Multicall3",
            ProtocolFamily: "Infrastructure",
            Functions:
            [
                new SeedFunction("aggregate3", "0x82ad56cb",
                    ["bytes"])
            ])
    ];

    /// <summary>
    /// Known whale / high-activity addresses useful for generating realistic
    /// "address" arguments in eth_call test cases.
    /// </summary>
    public static readonly string[] KnownAddresses =
    [
        "0x28C6c06298d514Db089934071355E5743bf21d60", // Binance 14 (hot wallet)
        "0x21a31Ee1afC51d94C2eFcCAa2092aD1028285549", // Binance 36
        "0xDFd5293D8e347dFe59E90eFd55b2956a1343963d", // Binance 16
        "0x47ac0Fb4F2D84898e4D9E7b4DaB3C24507a6D503", // Binance 8
        "0xF977814e90dA44bFA03b6295A0616a897441aceC", // Binance 8 (another)
        "0xBE0eB53F46cd790Cd13851d5EFf43D12404d33E8", // Binance 7
        "0xDA9dfA130Df4dE4673b89022EE50ff26f6EA73Cf", // Kraken 13
        "0xae2Fc483527B8EF99EB5D9B44875F005ba1FaE13", // Jump Trading
        "0x56Eddb7aa87536c09CCc2793473599fD21A8b17F", // Wintermute
        "0x0716a17FBAEe714f1E6aB0f9d59edbC5f09815C0", // Jump Trading 2
        "0xA7EFAe728D2936e78BDA97dc267687568dD593f3", // Lido multisig
        "0xC02aaA39b223FE8D0A0e5C4F27eAD9083C756Cc2", // WETH contract
        "0xdAC17F958D2ee523a2206206994597C13D831ec7", // USDT contract
        "0xA0b86991c6218b36c1d19D4a2e9Eb0cE3606eB48", // USDC contract
        "0x6B175474E89094C44Da98b954EedeAC495271d0F", // DAI contract
        "0xae7ab96520DE3A18E5e111B5EaAb095312D7fE84", // stETH contract
        "0x7f39C581F595B53c5cb19bD0b3f8dA6c935E2Ca0"  // wstETH contract
    ];

    /// <summary>
    /// Well-known Balancer V2 pool IDs for use in getPoolTokens calls.
    /// </summary>
    public static readonly string[] BalancerPoolIds =
    [
        // wstETH-WETH pool
        "0x32296969ef14eb0c6d29669c550d4a0449130230000200000000000000000080",
        // BAL-WETH 80/20 pool
        "0x5c6ee304399dbdb9c8ef030ab642b10820db8f5600020000000000000000014",
        // rETH-WETH pool
        "0x1e19cf2d73a72ef1332c882f20534b6519be0276000200000000000000000112",
        // USDC-DAI-USDT pool
        "0x06df3b2bbb68adc8b0e302443692037ed9f91b42000000000000000000000063"
    ];

    /// <summary>
    /// Known heavy / historically interesting Ethereum block numbers.
    /// </summary>
    public static readonly long[] HeavyBlockNumbers =
    [
        10_861_674,  // SushiSwap vampire attack (Aug 2020)
        11_400_000,  // Early DeFi summer peak (Dec 2020)
        12_244_000,  // Gas price spike (April 2021)
        12_965_000,  // EIP-1559 activation, block 12965000 (Aug 2021)
        14_600_000,  // Terra/Luna collapse traffic (April 2022)
        15_537_393,  // The Merge (Sept 2022)
        16_000_000,  // Post-merge high activity (Nov 2022)
        17_034_870,  // Shanghai/Capella upgrade (April 2023)
        17_300_000,  // Memecoin summer peak (May 2023)
        19_426_587,  // Dencun upgrade (March 2024)
        20_500_000   // Recent high-load block
    ];

    /// <summary>
    /// Look up a contract by its address (case-insensitive).
    /// </summary>
    public static SeedContract? FindByAddress(string address)
    {
        return Array.Find(Contracts,
            c => c.Address.Equals(address, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Get all contracts in the same protocol family.
    /// </summary>
    public static SeedContract[] GetFamilyMembers(string protocolFamily)
    {
        return Array.FindAll(Contracts,
            c => c.ProtocolFamily.Equals(protocolFamily, StringComparison.OrdinalIgnoreCase));
    }
}
