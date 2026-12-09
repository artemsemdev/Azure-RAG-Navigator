using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace RAGNavigator.Web.Components.Pages;

public partial class Chat : IAsyncDisposable
{
    [Inject] private IJSRuntime JavaScript { get; set; } = null!;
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
            Messages.Clear();
            if (thread?.Messages is { } history)
                Messages.AddRange(history.Select(item => new ChatMessage(item.Role, item.Content) { RunId = item.RunId }));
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
        ThreadId = thread.ThreadId;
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
        Error = null;
        try
        {
            if (ThreadId is null)
                await CreateThread();
            if (ThreadId is not { } id)
                return;

            Question = "";
            Messages.Add(new ChatMessage("user", question));
            Current = new ChatMessage("assistant", "");
            Messages.Add(Current);
            var index = Threads.FindIndex(thread => thread.ThreadId == id);
            if (index >= 0 && Threads[index].Title is null)
                Threads[index] = Threads[index] with { Title = question };
            StateHasChanged();
            var status = await _api!.InvokeAsync<int>("stream", id, question, false, _receiver);
            if (status == 0)
            {
                if (Current.Text.Length == 0)
                    Current.Text = "Stopped.";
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
            case "token":
                message.Text += data.GetProperty("delta").GetString();
                break;
            case "run.completed":
                message.Completed = true;
                message.Text = data.GetProperty("answer").GetString() ?? "";
                break;
            case "run.failed":
                message.Completed = true;
                Error = "The agent could not complete this answer.";
                break;
        }
        StateHasChanged();
    });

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

    private async ValueTask<ApiResponse> Request(string path, string method = "GET")
    {
        try
        {
            return await _api!.InvokeAsync<ApiResponse>("request", path, method);
        }
        catch (JSException)
        {
            return new ApiResponse(503, default);
        }
    }

    private static string StatusMessage(int status) => status switch
    {
        401 => "Sign in to access the chat.",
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
    private sealed record MessageDto(string Role, string Content, Guid? RunId);

    private sealed class ChatMessage(string role, string text)
    {
        public string Role { get; } = role;
        public string Text { get; set; } = text;
        public Guid? RunId { get; set; }
        public bool Completed { get; set; }
    }
}
