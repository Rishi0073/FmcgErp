using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;
using FmcgErp.Companion.Shared;

namespace FmcgErp.Desktop.Services;

public class BluetoothBillingServer : IDisposable
{
    private RfcommServiceProvider? _rfcommProvider;
    private StreamSocketListener? _socketListener;
    private StreamSocket? _activeSocket;
    private DataWriter? _writer;
    private DataReader? _reader;
    private CancellationTokenSource? _cancellationTokenSource;
    private readonly Guid _serviceUuid = Guid.Parse("90912829-ad71-4c57-8593-79528b58bfbe"); // Custom SPP UUID

    public event EventHandler<string>? DeviceConnected;
    public event EventHandler? DeviceDisconnected;
    public event EventHandler<BluetoothMessage>? MessageReceived;
    public event EventHandler<string>? ErrorOccurred;

    public bool IsConnected => _activeSocket != null;
    public string ConnectedDeviceName { get; private set; } = string.Empty;

    public async Task StartAsync()
    {
        try
        {
            _rfcommProvider = await RfcommServiceProvider.CreateAsync(RfcommServiceId.FromUuid(_serviceUuid));
            
            _socketListener = new StreamSocketListener();
            _socketListener.ConnectionReceived += OnConnectionReceived;

            await _socketListener.BindServiceNameAsync(_rfcommProvider.ServiceId.AsString(),
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);

            // Set the SDP record
            _rfcommProvider.StartAdvertising(_socketListener, true);
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Failed to start Bluetooth server: {ex.Message}");
        }
    }

    private async void OnConnectionReceived(StreamSocketListener sender, StreamSocketListenerConnectionReceivedEventArgs args)
    {
        try
        {
            // Close any existing connection (single client only)
            Disconnect();

            _activeSocket = args.Socket;
            ConnectedDeviceName = _activeSocket.Information.RemoteHostName?.DisplayName ?? "Unknown Android Device";
            
            _writer = new DataWriter(_activeSocket.OutputStream);
            _reader = new DataReader(_activeSocket.InputStream);
            _reader.InputStreamOptions = InputStreamOptions.Partial;

            _cancellationTokenSource = new CancellationTokenSource();

            DeviceConnected?.Invoke(this, ConnectedDeviceName);

            // Start listening for messages
            await ListenForMessagesAsync(_cancellationTokenSource.Token);
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Connection error: {ex.Message}");
            Disconnect();
        }
    }

    private async Task ListenForMessagesAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // Read a 4-byte length prefix
                uint sizeFieldCount = await _reader!.LoadAsync(sizeof(uint));
                if (sizeFieldCount != sizeof(uint))
                {
                    break; // Client disconnected
                }

                uint messageLength = _reader.ReadUInt32();

                // Read the JSON string
                uint actualStringLength = await _reader.LoadAsync(messageLength);
                if (actualStringLength != messageLength)
                {
                    break;
                }

                string json = _reader.ReadString(actualStringLength);

                if (!string.IsNullOrWhiteSpace(json))
                {
                    var msg = JsonSerializer.Deserialize<BluetoothMessage>(json);
                    if (msg != null)
                    {
                        MessageReceived?.Invoke(this, msg);
                    }
                }
            }
        }
        catch (Exception ex) when (ex.HResult == unchecked((int)0x80072745) || ex.HResult == unchecked((int)0x80072746))
        {
            // Connection closed remotely
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Error reading message: {ex.Message}");
        }
        finally
        {
            Disconnect();
        }
    }

    public async Task SendMessageAsync(string type, object payload)
    {
        if (_activeSocket == null || _writer == null) return;

        try
        {
            var msg = new BluetoothMessage
            {
                Type = type,
                Payload = JsonSerializer.Serialize(payload)
            };

            string json = JsonSerializer.Serialize(msg);
            
            // Length-prefixed framing
            uint length = _writer.MeasureString(json);
            _writer.WriteUInt32(length);
            _writer.WriteString(json);
            
            await _writer.StoreAsync();
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Failed to send message: {ex.Message}");
            Disconnect();
        }
    }

    public void Disconnect()
    {
        if (_activeSocket != null)
        {
            _cancellationTokenSource?.Cancel();
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;

            _reader?.Dispose();
            _writer?.Dispose();
            _activeSocket?.Dispose();
            _activeSocket = null;

            ConnectedDeviceName = string.Empty;
            DeviceDisconnected?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        Disconnect();
        _rfcommProvider?.StopAdvertising();
        _socketListener?.Dispose();
    }
}
