using System;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;
using FmcgErp.Companion.Shared;

namespace FmcgErp.Companion.Simulator;

public class BluetoothClient : IDisposable
{
    private StreamSocket? _socket;
    private DataWriter? _writer;
    private DataReader? _reader;
    private CancellationTokenSource? _cts;
    private readonly Guid _serviceUuid = Guid.Parse("90912829-ad71-4c57-8593-79528b58bfbe");

    public event EventHandler<BluetoothMessage>? MessageReceived;
    public event EventHandler<string>? ErrorOccurred;
    public event EventHandler? Disconnected;

    public bool IsConnected => _socket != null;

    public async Task<bool> ConnectAsync()
    {
        try
        {
            Console.WriteLine("Searching for FMCG ERP Bluetooth server...");
            
            // Find RFCOMM services matching the UUID
            var selector = RfcommDeviceService.GetDeviceSelector(RfcommServiceId.FromUuid(_serviceUuid));
            var devices = await DeviceInformation.FindAllAsync(selector);
            
            if (devices.Count == 0)
            {
                Console.WriteLine("No server found.");
                return false;
            }

            var serviceInfo = devices[0];
            Console.WriteLine($"Found service on device: {serviceInfo.Name}");

            var service = await RfcommDeviceService.FromIdAsync(serviceInfo.Id);
            if (service == null)
            {
                Console.WriteLine("Failed to access service.");
                return false;
            }

            _socket = new StreamSocket();
            await _socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName,
                SocketProtectionLevel.BluetoothEncryptionAllowNullAuthentication);

            _writer = new DataWriter(_socket.OutputStream);
            _reader = new DataReader(_socket.InputStream);
            _reader.InputStreamOptions = InputStreamOptions.Partial;
            _cts = new CancellationTokenSource();

            Console.WriteLine("Connected!");

            _ = ListenForMessagesAsync(_cts.Token);
            return true;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Connection failed: {ex.Message}");
            return false;
        }
    }

    private async Task ListenForMessagesAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                uint sizeFieldCount = await _reader!.LoadAsync(sizeof(uint));
                if (sizeFieldCount != sizeof(uint)) break;

                uint messageLength = _reader.ReadUInt32();

                uint actualStringLength = await _reader.LoadAsync(messageLength);
                if (actualStringLength != messageLength) break;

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
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, ex.Message);
        }
        finally
        {
            Disconnect();
        }
    }

    public async Task SendMessageAsync(string type, object payload)
    {
        if (_socket == null || _writer == null) return;

        try
        {
            var msg = new BluetoothMessage
            {
                Type = type,
                Payload = JsonSerializer.Serialize(payload)
            };

            string json = JsonSerializer.Serialize(msg);
            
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
        if (_socket != null)
        {
            _cts?.Cancel();
            _reader?.Dispose();
            _writer?.Dispose();
            _socket.Dispose();
            _socket = null;
            
            Disconnected?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        Disconnect();
    }
}
