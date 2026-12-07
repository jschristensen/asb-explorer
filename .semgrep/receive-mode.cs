using Azure.Messaging.ServiceBus;
using System.Threading.Tasks;

class ReceiveModeExamples
{
    async Task ProcessAsync(ServiceBusReceiver receiver, ServiceBusReceivedMessage message)
    {
        // ruleid: receive-mode
        var destructive = ServiceBusReceiveMode.ReceiveAndDelete;
        // ruleid: receive-mode
        var qualified = Azure.Messaging.ServiceBus.ServiceBusReceiveMode.ReceiveAndDelete;
        // ruleid: receive-mode
        var globalQualified = global::Azure.Messaging.ServiceBus.ServiceBusReceiveMode.ReceiveAndDelete;

        var options = new ServiceBusReceiverOptions
        {
            // ok: receive-mode
            ReceiveMode = ServiceBusReceiveMode.PeekLock
        };
        // ok: receive-mode
        await receiver.CompleteMessageAsync(message);
    }
}
