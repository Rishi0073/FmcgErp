using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FmcgErp.Companion.Shared;
using Serilog;

namespace FmcgErp.Desktop.Services;

public class WifiBillingServer : IDisposable
{
    private TcpListener? _listener;
    private TcpClient? _activeClient;
    private BinaryWriter? _writer;
    private BinaryReader? _reader;
    private CancellationTokenSource? _cancellationTokenSource;
    private readonly int _port = 9090;

    public event EventHandler<string>? DeviceConnected;
    public event EventHandler? DeviceDisconnected;
    public event EventHandler<BluetoothMessage>? MessageReceived;
    public event EventHandler<string>? ErrorOccurred;

    public bool IsConnected => _activeClient != null && _activeClient.Connected;
    public string ConnectedDeviceName { get; private set; } = string.Empty;

    public string LocalIpAddress { get; private set; } = "127.0.0.1";

    public WifiBillingServer()
    {
        LocalIpAddress = GetLocalIPAddress();
        _ = StartAsync();
    }

    private string GetLocalIPAddress()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            socket.Connect("8.8.8.8", 65530);
            if (socket.LocalEndPoint is IPEndPoint endPoint)
            {
                return endPoint.Address.ToString();
            }
        }
        catch
        {
            // Fallback to DNS enumeration
            try
            {
                var host = Dns.GetHostEntry(Dns.GetHostName());
                foreach (var ip in host.AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork && 
                        !IPAddress.IsLoopback(ip) && 
                        !ip.ToString().StartsWith("169.254"))
                    {
                        return ip.ToString();
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Failed to get local IP address");
            }
        }
        return "127.0.0.1";
    }

    public async Task StartAsync()
    {
        try
        {
            _listener = new TcpListener(IPAddress.Any, _port);
            _listener.Start();
            Log.Information("Wi-Fi billing server listening on 0.0.0.0:{Port} (Local IP: {LocalIp})", _port, LocalIpAddress);

            // Fire and forget listening loop
            _ = AcceptClientsAsync();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Failed to start Wi-Fi server");
            ErrorOccurred?.Invoke(this, $"Failed to start Wi-Fi server: {ex.Message}");
        }
        await Task.CompletedTask;
    }

    private async Task AcceptClientsAsync()
    {
        try
        {
            while (_listener != null)
            {
                var client = await _listener.AcceptTcpClientAsync();
                
                // Disconnect existing client if any
                Disconnect();

                _activeClient = client;
                ConnectedDeviceName = ((IPEndPoint?)client.Client.RemoteEndPoint)?.Address.ToString() ?? "Unknown Device";

                var stream = client.GetStream();
                _writer = new BinaryWriter(stream);
                _reader = new BinaryReader(stream);

                _cancellationTokenSource = new CancellationTokenSource();

                DeviceConnected?.Invoke(this, ConnectedDeviceName);

                // Start listening for messages
                _ = ListenForMessagesAsync(_cancellationTokenSource.Token);
            }
        }
        catch (ObjectDisposedException)
        {
            // Server stopped
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Accept client error: {ex.Message}");
        }
    }

    private async Task ListenForMessagesAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(() =>
            {
                while (!cancellationToken.IsCancellationRequested && _reader != null)
                {
                    try
                    {
                        uint messageLength = _reader.ReadUInt32();

                        byte[] buffer = _reader.ReadBytes((int)messageLength);
                        if (buffer.Length != messageLength)
                        {
                            break; // Client disconnected or partial read
                        }

                        string json = System.Text.Encoding.UTF8.GetString(buffer);

                        if (!string.IsNullOrWhiteSpace(json))
                        {
                            var msg = JsonSerializer.Deserialize<BluetoothMessage>(json);
                            if (msg != null)
                            {
                                MessageReceived?.Invoke(this, msg);
                            }
                        }
                    }
                    catch (EndOfStreamException)
                    {
                        break; // Disconnected
                    }
                    catch (IOException)
                    {
                        break; // Disconnected
                    }
                }
            }, cancellationToken);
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

    public Task SendMessageAsync(string type, object payload)
    {
        if (!IsConnected || _writer == null) return Task.CompletedTask;

        try
        {
            var msg = new BluetoothMessage
            {
                Type = type,
                Payload = JsonSerializer.Serialize(payload)
            };

            string json = JsonSerializer.Serialize(msg);
            byte[] bytes = System.Text.Encoding.UTF8.GetBytes(json);
            
            // Length-prefixed framing (4 bytes)
            _writer.Write((uint)bytes.Length);
            _writer.Write(bytes);
            _writer.Flush();
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Failed to send message: {ex.Message}");
            Disconnect();
        }

        return Task.CompletedTask;
    }

    public void Disconnect()
    {
        if (_activeClient != null)
        {
            _cancellationTokenSource?.Cancel();
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;

            _reader?.Dispose();
            _reader = null;

            _writer?.Dispose();
            _writer = null;

            _activeClient?.Dispose();
            _activeClient = null;

            ConnectedDeviceName = string.Empty;
            DeviceDisconnected?.Invoke(this, EventArgs.Empty);
        }
    }

    public void Dispose()
    {
        Disconnect();
        _listener?.Stop();
        _listener = null;
    }
}
