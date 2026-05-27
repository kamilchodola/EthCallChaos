using System.Threading.Channels;
using EthCallChaos.Models;

namespace EthCallChaos.Workers;

public static class ValidationQueue
{
    public static readonly Channel<TestCase> Channel =
        System.Threading.Channels.Channel.CreateBounded<TestCase>(
            new BoundedChannelOptions(100)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false
            });
}
