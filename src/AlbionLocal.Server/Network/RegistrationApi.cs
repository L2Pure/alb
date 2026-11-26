using System.Net;
using System.Text;
using System.Text.Json;
using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Data;

namespace AlbionLocal.Server.Network;

public sealed class RegistrationApi : IDisposable
{
    private HttpListener? _listener;
    private readonly ICharacterRepository _characters;
    private readonly AccountLevel _defaultLevel;
    private readonly int _port;
    private bool _running;

    public RegistrationApi(ICharacterRepository characters, AccountLevel defaultLevel, int port)
    {
        _characters = characters;
        _defaultLevel = defaultLevel;
        _port = port;
    }

    public void Start()
    {
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://*:{_port}/register/");
            _listener.Start();
        }
        catch (Exception)
        {
            try { _listener?.Close(); } catch { }
            try
            {
                _listener = new HttpListener();
                _listener.Prefixes.Add($"http://localhost:{_port}/register/");
                _listener.Prefixes.Add($"http://127.0.0.1:{_port}/register/");
                _listener.Start();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[warn] Could not start registration API on port {_port}: {ex.Message}");
                _listener = null;
                return;
            }
        }
        _running = true;
        _ = Task.Run(Listen);
    }

    private async Task Listen()
    {
        while (_running && _listener != null)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                await HandleRequest(context);
            }
            catch (Exception ex) when (_running)
            {
                Console.WriteLine($"API error: {ex.Message}");
            }
        }
    }

    private async Task HandleRequest(HttpListenerContext context)
    {
        var response = context.Response;
        
        // Add CORS headers for simplicity as it's a local tool
        response.Headers.Add("Access-Control-Allow-Origin", "*");
        response.Headers.Add("Access-Control-Allow-Methods", "POST, OPTIONS");
        response.Headers.Add("Access-Control-Allow-Headers", "Content-Type");

        if (context.Request.HttpMethod == "OPTIONS")
        {
            response.StatusCode = (int)HttpStatusCode.OK;
            response.Close();
            return;
        }

        if (context.Request.HttpMethod != "POST")
        {
            response.StatusCode = (int)HttpStatusCode.MethodNotAllowed;
            response.Close();
            return;
        }

        try
        {
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            var body = await reader.ReadToEndAsync();
            
            // ВРЕМЕННЫЙ ВЫВОД ДЛЯ ОТЛАДКИ
            Console.WriteLine($"Received JSON: {body}"); 
            
            var data = JsonSerializer.Deserialize<RegistrationRequest>(body, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            if (data == null || string.IsNullOrWhiteSpace(data.Username) || string.IsNullOrWhiteSpace(data.Password))
            {
                throw new Exception("Invalid request");
            }

            // Reuse existing logic from AccountCommands
            if (Account.KeyOf(data.Username).Length == 0) throw new Exception("Invalid username");
            
            // Minimal password validation check if needed, reuse Passwords.Check logic
            if (Passwords.Check(data.Password, data.Username) != PasswordProblem.None)
                throw new Exception("Password not accepted");

            var made = _characters.CreateAccount(data.Username, Passwords.Hash(data.Password), _defaultLevel);

            if (made == null)
            {
                throw new Exception("Account already exists");
            }

            var json = JsonSerializer.Serialize(new { success = true, message = $"Account '{data.Username}' created" });
            var buffer = Encoding.UTF8.GetBytes(json);
            response.StatusCode = (int)HttpStatusCode.OK;
            response.ContentType = "application/json";
            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
        }
        catch (Exception ex)
        {
            var json = JsonSerializer.Serialize(new { success = false, message = ex.Message });
            var buffer = Encoding.UTF8.GetBytes(json);
            response.StatusCode = (int)HttpStatusCode.BadRequest;
            response.ContentType = "application/json";
            await response.OutputStream.WriteAsync(buffer, 0, buffer.Length);
        }
        finally
        {
            response.Close();
        }
    }

    public void Dispose()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
        try { _listener?.Close(); } catch { }
    }

    private class RegistrationRequest
    {
        [System.Text.Json.Serialization.JsonPropertyName("username")]
        public string Username { get; set; } = "";
        
        [System.Text.Json.Serialization.JsonPropertyName("password")]
        public string Password { get; set; } = "";
    }
}
