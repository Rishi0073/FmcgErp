using System;
using System.Threading.Tasks;
using FmcgErp.Companion.Shared;

namespace FmcgErp.Companion;

public interface IBluetoothClient
{
    event EventHandler<BluetoothMessage>? MessageReceived;
    event EventHandler<string>? ErrorOccurred;
    event EventHandler? Disconnected;

    bool IsConnected { get; }

    Task<bool> ConnectAsync(string ipAddress);
    Task SendMessageAsync(string type, object payload);
    void Disconnect();
}
