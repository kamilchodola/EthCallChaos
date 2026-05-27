using EthCallChaos.Models;

namespace EthCallChaos.Chaos.Mutators;

public interface IMutator
{
    string Name { get; }
    TestCase Mutate(TestCase parent, Random rng);
    bool CanMutate(TestCase testCase);
}
