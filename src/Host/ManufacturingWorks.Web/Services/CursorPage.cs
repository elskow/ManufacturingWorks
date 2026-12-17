namespace ManufacturingWorks.Web.Services;

public sealed class CursorPage<T>(Func<string?, CancellationToken, Task<ApiResponse<Page<T>>>> fetch)
{
    private readonly List<string?> _cursors = [null];
    private int _index;
    private string? _next;

    public IReadOnlyList<T> Rows { get; private set; } = [];

    public ApiProblem? Problem { get; private set; }

    public bool Loading { get; private set; }

    public int PageNumber => _index + 1;

    public bool HasPrevious => _index > 0;

    public bool HasNext => _next is not null;

    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        _cursors.RemoveRange(1, _cursors.Count - 1);
        _index = 0;
        await FetchAsync(null, cancellationToken);
    }

    public async Task NextAsync(CancellationToken cancellationToken = default)
    {
        if (_next is null)
        {
            return;
        }

        var cursor = _next;

        if (_cursors.Count > _index + 1)
        {
            _cursors.RemoveRange(_index + 1, _cursors.Count - _index - 1);
        }

        _cursors.Add(cursor);
        _index++;
        await FetchAsync(cursor, cancellationToken);
    }

    public async Task PreviousAsync(CancellationToken cancellationToken = default)
    {
        if (_index == 0)
        {
            return;
        }

        _index--;
        await FetchAsync(_cursors[_index], cancellationToken);
    }

    private async Task FetchAsync(string? cursor, CancellationToken cancellationToken)
    {
        Loading = true;
        Problem = null;

        var result = await fetch(cursor, cancellationToken);

        Loading = false;

        if (!result.Ok || result.Value is null)
        {
            Problem = result.Problem;
            Rows = [];
            _next = null;
            return;
        }

        Rows = result.Value.Items;
        _next = result.Value.Meta.HasMore ? result.Value.Meta.NextCursor : null;
    }
}
