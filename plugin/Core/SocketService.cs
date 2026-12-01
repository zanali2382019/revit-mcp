using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;
using RevitMCPSDK.API.Interfaces;
using revit_mcp_plugin.Licensing;
using revit_mcp_plugin.Utils;

namespace revit_mcp_plugin.Core
{
    public class SocketService
    {
        private const int MaxRequestBytes = 1024 * 1024; // 1 MB safety limit
        private static SocketService _instance;
        private TcpListener _listener;
        private TcpListener _httpListener;
        private Thread _listenerThread;
        private Thread _httpThread;
        private volatile bool _isRunning;
        private int _port = 8080;
        private int _httpPort = 8088;
        private string _authToken;
        private UIApplication _uiApp;
        private ICommandRegistry _commandRegistry;
        private McpProtocolHandler _protocolHandler;
        private string _lastError = string.Empty;

        public static SocketService Instance
        {
            get
            {
                if (_instance == null)
                    _instance = new SocketService();
                return _instance;
            }
        }

        private SocketService()
        {
            _commandRegistry = new RevitCommandRegistry();
        }

        public bool IsRunning => _isRunning;
        public string LastError => _lastError;
        public int HttpPort => _httpPort;
        public string AuthToken => _authToken;

        public int Port
        {
            get => _port;
            set => _port = value;
        }

        public void Initialize(UIApplication uiApp)
        {
            _uiApp = uiApp;
            RevitApiDispatcher.Instance.Initialize(uiApp);
            _commandRegistry = RevitApiDispatcher.Instance.CommandRegistry;
            _protocolHandler = new McpProtocolHandler(ExecuteRegisteredCommand);
            _port = 8080;
            _httpPort = 8088;
            EnsureAuthToken();
            StructuredLogger.Info("MCPServer", $"Local MCP server initialized (TCP 127.0.0.1:{_port}, HTTP 127.0.0.1:{_httpPort}/mcp/).");
        }

        private object ExecuteRegisteredCommand(string toolName, JObject normalizedArgs, string requestId, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if (!_commandRegistry.TryGetCommand(toolName, out var command))
                throw new InvalidOperationException($"Command '{toolName}' is not registered.");
            return command.Execute(normalizedArgs, requestId);
        }

        private void EnsureAuthToken()
        {
            string tokenPath = Path.Combine(StructuredLogger.GetAppDataRoot(), "mcp-token.txt");
            if (File.Exists(tokenPath))
            {
                string existing = File.ReadAllText(tokenPath, Encoding.UTF8).Trim();
                if (existing.Length >= 24)
                {
                    _authToken = existing;
                    return;
                }
            }

            byte[] bytes = new byte[24];
            using (var rng = RandomNumberGenerator.Create())
            {
                rng.GetBytes(bytes);
            }
            _authToken = Convert.ToBase64String(bytes).Replace("+", "-").Replace("/", "_").TrimEnd('=');
            File.WriteAllText(tokenPath, _authToken, Encoding.UTF8);
        }

        public void Start()
        {
            if (_isRunning) return;

            if (TrialGuard.IsExpired(out string reason))
            {
                _lastError = "Trial expired: " + reason;
                StructuredLogger.Warn("MCPServer", "Refused to start local MCP server because trial expired.");
                return;
            }

            if (_protocolHandler == null)
            {
                _protocolHandler = new McpProtocolHandler(ExecuteRegisteredCommand);
                EnsureAuthToken();
            }

            try
            {
                _lastError = string.Empty;
                _listener = new TcpListener(IPAddress.Loopback, _port);
                _listener.Start();

                _httpListener = new TcpListener(IPAddress.Loopback, _httpPort);
                _httpListener.Start();

                _isRunning = true;

                _listenerThread = new Thread(ListenForClients) { IsBackground = true, Name = "RevitMCP-TcpServer" };
                _listenerThread.Start();

                _httpThread = new Thread(ListenForHttp) { IsBackground = true, Name = "RevitMCP-HttpServer" };
                _httpThread.Start();

                StructuredLogger.Info("MCPServer", $"Local MCP server started on 127.0.0.1:{_port} (TCP) and http://127.0.0.1:{_httpPort}/mcp/ (Streamable HTTP).");
            }
            catch (Exception ex)
            {
                _isRunning = false;
                _lastError = ex.Message;
                try { _listener?.Stop(); } catch { }
                try { _httpListener?.Stop(); } catch { }
                StructuredLogger.Error("MCPServer", "Failed to start local MCP server", ex);
            }
        }

        public void Stop()
        {
            if (!_isRunning) return;

            try
            {
                _isRunning = false;
                try { _listener?.Stop(); } catch { }
                try { _httpListener?.Stop(); } catch { }
                _listener = null;
                _httpListener = null;

                _listenerThread?.Join(1000);
                _httpThread?.Join(1000);
                StructuredLogger.Info("MCPServer", "Local MCP server stopped.");
            }
            catch (Exception ex)
            {
                StructuredLogger.Error("MCPServer", "Error stopping local MCP server", ex);
            }
        }

        private void ListenForClients()
        {
            try
            {
                while (_isRunning)
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    new Thread(HandleClientCommunication) { IsBackground = true }.Start(client);
                }
            }
            catch (SocketException) { }
            catch (Exception ex) { StructuredLogger.Error("MCPServer", "TCP listener error", ex); }
        }

        private void HandleClientCommunication(object clientObj)
        {
            using (TcpClient tcpClient = (TcpClient)clientObj)
            using (NetworkStream stream = tcpClient.GetStream())
            {
                try
                {
                    byte[] buffer = new byte[16384];
                    while (_isRunning && tcpClient.Connected)
                    {
                        int bytesRead = stream.Read(buffer, 0, buffer.Length);
                        if (bytesRead <= 0) break;

                        string message = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                        string response = _protocolHandler.ProcessMessage(message);
                        if (response != null)
                        {
                            byte[] responseData = Encoding.UTF8.GetBytes(response);
                            stream.Write(responseData, 0, responseData.Length);
                        }
                    }
                }
                catch (IOException) { }
                catch (Exception ex) { StructuredLogger.Error("MCPServer", "TCP client error", ex); }
            }
        }

        private void ListenForHttp()
        {
            try
            {
                while (_isRunning)
                {
                    TcpClient client = _httpListener.AcceptTcpClient();
                    ThreadPool.QueueUserWorkItem(_ => HandleHttpTcpClient(client));
                }
            }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            catch (Exception ex) { StructuredLogger.Error("MCPServer", "HTTP listener error", ex); }
        }

        private void HandleHttpTcpClient(TcpClient client)
        {
            using (client)
            using (NetworkStream stream = client.GetStream())
            {
                try
                {
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    string requestLine = ReadLineAscii(stream);
                    if (string.IsNullOrWhiteSpace(requestLine))
                        return;

                    string[] reqParts = requestLine.Split(' ');
                    string method = reqParts.Length > 0 ? reqParts[0].ToUpperInvariant() : "";
                    string path = reqParts.Length > 1 ? reqParts[1] : "/";

                    string line;
                    while (!string.IsNullOrEmpty(line = ReadLineAscii(stream)))
                    {
                        int idx = line.IndexOf(':');
                        if (idx > 0)
                        {
                            string k = line.Substring(0, idx).Trim();
                            string v = line.Substring(idx + 1).Trim();
                            headers[k] = v;
                        }
                    }

                    int contentLength = 0;
                    if (headers.TryGetValue("Content-Length", out string clStr))
                    {
                        int.TryParse(clStr, out contentLength);
                    }

                    if (contentLength > MaxRequestBytes)
                    {
                        WriteHttpResponse(stream, 413, "Payload Too Large", "Request too large.");
                        return;
                    }

                    byte[] bodyBytes = new byte[Math.Max(0, contentLength)];
                    int totalRead = 0;
                    while (totalRead < contentLength)
                    {
                        int n = stream.Read(bodyBytes, totalRead, contentLength - totalRead);
                        if (n <= 0) break;
                        totalRead += n;
                    }

                    if (headers.TryGetValue("Origin", out string origin) && !string.IsNullOrEmpty(origin))
                    {
                        if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri originUri) ||
                            (!string.Equals(originUri.Host, "127.0.0.1", StringComparison.OrdinalIgnoreCase) &&
                             !string.Equals(originUri.Host, "localhost", StringComparison.OrdinalIgnoreCase)))
                        {
                            WriteHttpResponse(stream, 403, "Forbidden", "Forbidden origin.");
                            return;
                        }
                    }

                    if (!headers.TryGetValue("Authorization", out string auth) ||
                        !string.Equals(auth, "Bearer " + _authToken, StringComparison.Ordinal))
                    {
                        WriteHttpResponse(stream, 401, "Unauthorized", "Unauthorized.");
                        return;
                    }

                    if (!string.Equals(method, "POST", StringComparison.Ordinal))
                    {
                        WriteHttpResponse(stream, 405, "Method Not Allowed", "Only POST is supported.");
                        return;
                    }

                    if (!path.StartsWith("/mcp", StringComparison.OrdinalIgnoreCase))
                    {
                        WriteHttpResponse(stream, 404, "Not Found", "Not Found.");
                        return;
                    }

                    if (contentLength <= 0)
                    {
                        WriteHttpResponse(stream, 400, "Bad Request", "Invalid Content-Length.");
                        return;
                    }

                    string body = Encoding.UTF8.GetString(bodyBytes, 0, totalRead);
                    string resultJson = _protocolHandler.ProcessMessage(body);
                    if (resultJson == null)
                    {
                        WriteHttpResponse(stream, 202, "Accepted", "");
                        return;
                    }

                    WriteHttpResponse(stream, 200, "OK", resultJson, "application/json; charset=utf-8");
                }
                catch (Exception ex)
                {
                    StructuredLogger.Error("MCPServer", "HTTP request error", ex);
                    try { WriteHttpResponse(stream, 500, "Internal Server Error", "Internal error."); } catch { }
                }
            }
        }

        private static string ReadLineAscii(NetworkStream stream)
        {
            var bytes = new List<byte>();
            while (true)
            {
                int b = stream.ReadByte();
                if (b == -1) break;
                if (b == '\n') break;
                if (b != '\r') bytes.Add((byte)b);
                if (bytes.Count > 8192) break;
            }
            return Encoding.ASCII.GetString(bytes.ToArray());
        }

        private static void WriteHttpResponse(NetworkStream stream, int code, string reason, string body, string contentType = "text/plain; charset=utf-8")
        {
            byte[] payload = Encoding.UTF8.GetBytes(body ?? "");
            string header =
                $"HTTP/1.1 {code} {reason}\r\n" +
                $"Content-Type: {contentType}\r\n" +
                $"Content-Length: {payload.Length}\r\n" +
                $"Connection: close\r\n\r\n";
            byte[] headerBytes = Encoding.ASCII.GetBytes(header);
            stream.Write(headerBytes, 0, headerBytes.Length);
            if (payload.Length > 0)
                stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }
    }
}
