using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Crossover;

public interface ICrossover
{
    TestCase Cross(TestCase parentA, TestCase parentB, Random rng);
}
