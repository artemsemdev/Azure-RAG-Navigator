using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RAGNavigator.Contracts;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace RAGNavigator.Web.Components.Pages;

public partial class Chat : IAsyncDisposable
{
    [Inject] private IJSRuntime JavaScript { get; set; } = null!;
    [Inject] private IConfiguration Configuration { get; set; } = null!;
    [Inject] private IWebHostEnvironment Environment { get; set; } = null!;
    private bool InspectEnabled => Environment.IsDevelopment() && Configuration.GetValue("Features:Inspect", false) &&
        Configuration.GetValue("Security:DebugModeEnabled", true);
    private IReadOnlySet<string> AnswerLinkHosts =>
        (Configuration.GetSection("Security:AnswerLinkHosts").Get<string[]>() ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
    private bool Offline => string.Equals(Configuration["RAGNAV_MODE"], "offline", StringComparison.OrdinalIgnoreCase);
    private bool FeedbackEnabled => Configuration.GetValue("Features:LlmOps", false);
    private string? _retryQuestion;
    private List<ThreadDto> Threads { get; } = [];
    private List<ChatMessage> Messages { get; } = [];
    private ElementReference Composer { get; set; }
    private IJSObjectReference? _api;
    private DotNetObjectReference<Chat>? _receiver;
    private Guid? ThreadId { get; set; }
    private string Question { get; set; } = "";
    private string? Error { get; set; }
    private bool Ready { get; set; }
    private bool Loading { get; set; }
    private bool Sending { get; set; }
    private bool Busy => !Ready || Loading || Sending;
    private ChatMessage? Current { get; set; }
    private ChatMessage? Inspection { get; set; }

    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        if (!firstRender)
            return;

        try
        {
            _api = await JavaScript.InvokeAsync<IJSObjectReference>("import", "/js/agent-chat.js");
            _receiver = DotNetObjectReference.Create(this);
            await _api.InvokeVoidAsync("bindComposer", Composer, _receiver);
            var response = await Request("/api/threads");
            if (response.Status != 200)
            {
                Error = StatusMessage(response.Status);
                return;
            }
            Threads.AddRange(response.Data.Deserialize<ThreadDto[]>(JsonSerializerOptions.Web) ?? []);
            Ready = true;
            if (Threads.FirstOrDefault() is { } thread)
                await OpenThread(thread.ThreadId);
        }
        catch (JSException)
        {
            Error = "The chat could not connect. Refresh to try again.";
        }
        finally
        {
            StateHasChanged();
        }
    }

    private async Task OpenThread(Guid id)
    {
        if (Busy)
            return;
        Loading = true;
        Error = null;
        try
        {
            var response = await Request($"/api/threads/{id}");
            if (response.Status != 200)
            {
                Error = StatusMessage(response.Status);
                return;
            }
            var thread = response.Data.Deserialize<ThreadDto>(JsonSerializerOptions.Web);
            ThreadId = id;
            Inspection = null;
            _retryQuestion = null;
            Messages.Clear();
            if (thread?.Messages is { } history)
                Messages.AddRange(history.Select(item => new ChatMessage(item.Role, item.Content)
                {
                    RunId = item.RunId,
                    Html = item.Role == "assistant" ? AnswerMarkdown.Render(item.Content, item.Citations, AnswerLinkHosts) : null,
                    Citations = item.Citations ?? []
                }));
        }
        catch (JSException)
        {
            Error = "The conversation could not be loaded.";
        }
        finally
        {
            Loading = false;
        }
    }

    private async Task NewThread()
    {
        if (Busy)
            return;
        Loading = true;
        Error = null;
        try
        {
            await CreateThread();
        }
        catch (JSException)
        {
            Error = "A conversation could not be created.";
        }
        finally
        {
            Loading = false;
        }
    }

    private async Task CreateThread()
    {
        var response = await Request("/api/threads", "POST");
        if (response.Status != 201)
        {
            Error = StatusMessage(response.Status);
            return;
        }
        var thread = response.Data.Deserialize<ThreadDto>(JsonSerializerOptions.Web)!;
        Threads.Insert(0, thread);
        _retryQuestion = null;
        ThreadId = thread.ThreadId;
        Inspection = null;
        Messages.Clear();
    }

    private void SetQuestion(string question) => Question = question;

    [JSInvokable]
    public async Task Submit()
    {
        var question = Question.Trim();
        if (Busy || question.Length == 0)
            return;
        Sending = true;
        _retryQuestion = null;
        Error = null;
        try
        {
            if (ThreadId is null)
                await CreateThread();
            if (ThreadId is not { } id)
                return;

            Question = "";
            Messages.Add(new ChatMessage("user", question));
            Current = new ChatMessage("assistant", "")
            {
                Fingerprint = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(question)))[..12]
            };
            Messages.Add(Current);
            var index = Threads.FindIndex(thread => thread.ThreadId == id);
            if (index >= 0 && Threads[index].Title is null)
                Threads[index] = Threads[index] with { Title = question };
            StateHasChanged();
            var status = await _api!.InvokeAsync<int>("stream", id, question, InspectEnabled, _receiver);
            if (status == 0)
            {
                Current.Note = "Stopped.";
            }
            else if (status != 200 || !Current.Completed)
                Error ??= StatusMessage(status);
        }
        catch (JSException)
        {
            Error = "The connection was interrupted. Try again.";
        }
        finally
        {
            if (Error is not null && Current is not null)
                _retryQuestion = question;
            Current = null;
            Sending = false;
            await InvokeAsync(StateHasChanged);
        }
    }

    [JSInvokable]
    public Task Receive(JsonElement item) => InvokeAsync(() =>
    {
        if (Current is not { } message)
            return;
        var data = item.GetProperty("data");
        switch (item.GetProperty("type").GetString())
        {
            case "run.started":
                message.RunId = item.GetProperty("runId").GetGuid();
                break;
            case "node.started":
                message.Steps.TryAdd(data.GetProperty("step").GetInt32(), new AgentStep(data.GetProperty("node").GetString() ?? "node"));
                break;
            case "node.completed":
                var index = data.GetProperty("step").GetInt32();
                var node = data.GetProperty("node").GetString() ?? "node";
                message.Steps[index] = new AgentStep(node, data.GetProperty("durationMs").GetInt32());
                break;
            case "retrieval.results" when InspectEnabled:
                var chunks = data.GetProperty("results").Deserialize<ChunkHit[]>(JsonSerializerOptions.Web) ?? [];
                if (data.TryGetProperty("packed", out var packed) && packed.GetBoolean())
                    message.Packed = chunks.Select(chunk => chunk.ChunkId).ToHashSet(StringComparer.Ordinal);
                else
                    foreach (var chunk in chunks)
                        message.Retrieved.TryAdd(chunk.ChunkId, chunk);
                break;
            case "token":
                message.Text += data.GetProperty("delta").GetString();
                break;
            case "run.completed":
                message.Completed = true;
                message.Text = data.GetProperty("answer").GetString() ?? "";
                message.DurationMs = data.TryGetProperty("durationMs", out var duration) ? duration.GetInt32() : null;
                var usage = data.GetProperty("usage");
                message.Tokens = usage.GetProperty("inputTokens").GetInt32() + usage.GetProperty("outputTokens").GetInt32();
                message.Citations = data.GetProperty("citations").Deserialize<Citation[]>(JsonSerializerOptions.Web) ?? [];
                message.Html = AnswerMarkdown.Render(message.Text, message.Citations, AnswerLinkHosts);
                if (InspectEnabled)
                    message.Result = data.Deserialize<RunResult>(JsonSerializerOptions.Web);
                if (data.TryGetProperty("disposition", out var disposition) && disposition.GetString() == "insufficient_context")
                    message.Note = "The available sources do not support a complete answer.";
                else if (data.TryGetProperty("verification", out var verification) && verification.ValueKind == JsonValueKind.Object &&
                    verification.TryGetProperty("lowConfidence", out var confidence) && confidence.GetBoolean())
                    message.Note = "Low confidence. Review the cited passages before using this answer.";
                break;
            case "run.failed":
                message.Completed = true;
                Error = "The agent could not complete this answer.";
                break;
        }
        StateHasChanged();
    });

    private async Task Retry()
    {
        if (_retryQuestion is not { } question || Busy)
            return;
        Messages.RemoveRange(Messages.Count - 2, 2);
        Question = question;
        await Submit();
    }

    private async Task SendFeedback(ChatMessage message)
    {
        if (Sending || message.FeedbackBusy || message.FeedbackRecorded ||
            message.RunId is not { } run || message.Rating is not { } rating)
            return;
        message.FeedbackBusy = true;
        message.FeedbackError = null;
        try
        {
            var response = await Request($"/api/runs/{run}/feedback", "POST",
                new { rating, comment = message.FeedbackComment });
            if (response.Status == 202)
                message.FeedbackRecorded = true;
            else
                message.FeedbackError = response.Status switch
                {
                    429 => "Too many feedback requests. Wait a moment and retry.",
                    503 => "Feedback is temporarily unavailable.",
                    _ => "Feedback could not be sent."
                };
        }
        finally
        {
            message.FeedbackBusy = false;
        }
    }

    private async Task Stop()
    {
        try
        {
            await _api!.InvokeVoidAsync("stop");
        }
        catch (JSException)
        {
            Error = "The connection was interrupted.";
        }
    }

    private async ValueTask<ApiResponse> Request(string path, string method = "GET", object? body = null)
    {
        try
        {
            return await _api!.InvokeAsync<ApiResponse>("request", path, method, body);
        }
        catch (JSException)
        {
            return new ApiResponse(503, default);
        }
    }

    private static string StatusMessage(int status) => status switch
    {
        401 => "Sign in to access the chat.",
        422 => "The question was declined by the input safety policy.",
        429 => "Too many requests. Wait a moment and retry.",
        503 => "The agent is temporarily unavailable.",
        _ => "The request could not be completed. Try again."
    };

    public async ValueTask DisposeAsync()
    {
        _receiver?.Dispose();
        if (_api is not null)
        {
            try
            {
                await _api.InvokeVoidAsync("stop");
                await _api.DisposeAsync();
            }
            catch (JSDisconnectedException)
            {
                _api = null;
            }
        }
        GC.SuppressFinalize(this);
    }

    private sealed record ApiResponse(int Status, JsonElement Data);
    private sealed record ThreadDto(Guid ThreadId, string? Title, MessageDto[]? Messages);
    private sealed record MessageDto(string Role, string Content, Guid? RunId, Citation[]? Citations);

    private sealed class ChatMessage(string role, string text)
    {
        public string Role { get; } = role;
        public string Text { get; set; } = text;
        public Guid? RunId { get; set; }
        public bool Completed { get; set; }
        public string? Html { get; set; }
        public string? Note { get; set; }
        public IReadOnlyList<Citation> Citations { get; set; } = [];
        public int? Rating { get; set; }
        public string? FeedbackComment { get; set; }
        public string? FeedbackError { get; set; }
        public bool FeedbackBusy { get; set; }
        public bool FeedbackRecorded { get; set; }
        public SortedDictionary<int, AgentStep> Steps { get; } = [];
        public int? DurationMs { get; set; }
        public int? Tokens { get; set; }
        public Dictionary<string, ChunkHit> Retrieved { get; } = new(StringComparer.Ordinal);
        public HashSet<string> Packed { get; set; } = new(StringComparer.Ordinal);
        public RunResult? Result { get; set; }
        public string? Fingerprint { get; set; }
    }
}
