using System;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using FmcgErp.Companion.Shared;

namespace FmcgErp.Companion;

public class WifiClient : IBluetoothClient
{
    private TcpClient? _tcpClient;
    private BinaryWriter? _writer;
    private BinaryReader? _reader;
    private CancellationTokenSource? _cancellationTokenSource;

    public event EventHandler? Disconnected;
    public event EventHandler<BluetoothMessage>? MessageReceived;
    public event EventHandler<string>? ErrorOccurred;

    public bool IsConnected => _tcpClient != null && _tcpClient.Connected;

    public async Task<bool> ConnectAsync(string ipAddress)
    {
        try
        {
            

            _tcpClient = new TcpClient();
            await _tcpClient.ConnectAsync(ipAddress, 9090);

            var stream = _tcpClient.GetStream();
            _writer = new BinaryWriter(stream);
            _reader = new BinaryReader(stream);

            _cancellationTokenSource = new CancellationTokenSource();
            _ = ListenForMessagesAsync(_cancellationTokenSource.Token);

            
            return true;
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Failed to connect: {ex.Message}");
            
            Disconnect();
            return false;
        }
    }

    private async Task ListenForMessagesAsync(CancellationToken token)
    {
        try
        {
            await Task.Run(() =>
            {
                while (!token.IsCancellationRequested && _reader != null)
                {
                    try
                    {
                        uint messageLength = _reader.ReadUInt32();

                        byte[] buffer = _reader.ReadBytes((int)messageLength);
                        if (buffer.Length != messageLength)
                        {
                            break; // Disconnected
                        }

                        string json = Encoding.UTF8.GetString(buffer);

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
                        break;
                    }
                    catch (IOException)
                    {
                        break;
                    }
                }
            }, token);
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Error receiving message: {ex.Message}");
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
            byte[] bytes = Encoding.UTF8.GetBytes(json);

            _writer.Write((uint)bytes.Length);
            _writer.Write(bytes);
            _writer.Flush();
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(this, $"Error sending message: {ex.Message}");
            Disconnect();
        }

        return Task.CompletedTask;
    }

    public void Disconnect()
    {
        if (_tcpClient != null)
        {
            _cancellationTokenSource?.Cancel();
            _cancellationTokenSource?.Dispose();
            _cancellationTokenSource = null;

            _reader?.Dispose();
            _reader = null;

            _writer?.Dispose();
            _writer = null;

            _tcpClient?.Dispose();
            _tcpClient = null;

            Disconnected?.Invoke(this, EventArgs.Empty);        }
    }
}
