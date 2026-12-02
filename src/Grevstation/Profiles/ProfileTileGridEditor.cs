using Grevstation.Input;

namespace Grevstation.Profiles;

/// <summary>
/// Controller-first replacement for grev.dad's mouse-drag tile editor. A gamepad has no pointer,
/// so instead of drag-and-drop this drives a grid cursor: D-Pad/Left-Stick moves the cursor one
/// cell at a time (already surfaced as InputAction.Up/Down/Left/Right - see
/// MainWindow.AppControllerRuntime.cs), Accept (A) either picks up the tile under the cursor or
/// drops a held tile back down, and Back (B) cancels a pick-up and restores the tile's original
/// position. This is UI-agnostic on purpose: a XAML view renders whatever this reports and forwards
/// its own InputAction stream into HandleInput, the same way DashboardView already reacts to focus
/// movement today.
///
/// The same cursor/pick-up/drop model is intended to move to grev.dad's web tile editor too (driven
/// by keyboard arrows there, and by the Gamepad API when browsing from Grevstation's in-app browser),
/// so a profile's tile layout behaves identically however it was last edited.
/// </summary>
public enum ProfileTileEditorMode
{
    Browsing,
    Holding,
    Resizing
}

public sealed class ProfileTileGridEditor
{
    private List<ProfileTile> _tiles;
    private readonly ProfileTile? _reserved;

    private List<ProfileTile> _originalTiles;

    /// <param name="reserved">Cells no tile may use: grev.dad's profile card slot.</param>
    public ProfileTileGridEditor(IReadOnlyList<ProfileTile> tiles, ProfileTile? reserved = null)
    {
        _tiles = tiles.ToList();
        _originalTiles = tiles.ToList();
        // A layout from before the card slot existed may already use those cells; only reserve
        // the slot when it is free, so such a layout stays editable.
        _reserved = reserved is not null && !_tiles.Any(tile => ProfileTileGrid.Overlaps(tile, reserved)) ? reserved : null;
        var first = _tiles.FirstOrDefault();
        CursorX = first?.X ?? 0;
        CursorY = first?.Y ?? 0;
    }

    public IReadOnlyList<ProfileTile> Tiles => _tiles;

    /// <summary>True once the layout differs from what Load() started with - order-independent, so
    /// picking a tile up and dropping it back exactly where it was does not count as a change. The
    /// host uses this to warn before discarding unsaved work on Back, the same way leaving Edit
    /// Profile without saving already prompts elsewhere in the app.</summary>
    public bool IsDirty =>
        _tiles.Count != _originalTiles.Count ||
        !_tiles.OrderBy(tile => tile.TileId, StringComparer.Ordinal)
            .SequenceEqual(_originalTiles.OrderBy(tile => tile.TileId, StringComparer.Ordinal));

    public ProfileTile? Reserved => _reserved;

    private bool Blocked(ProfileTile candidate) =>
        _tiles.Any(other => other.TileId != candidate.TileId && ProfileTileGrid.Overlaps(candidate, other)) ||
        (_reserved is not null && ProfileTileGrid.Overlaps(candidate, _reserved));

    private IReadOnlyList<ProfileTile> Obstacles => _reserved is null ? _tiles : [.. _tiles, _reserved];
    public ProfileTileEditorMode Mode { get; private set; } = ProfileTileEditorMode.Browsing;
    public int CursorX { get; private set; }
    public int CursorY { get; private set; }

    /// <summary>The tile currently picked up or being resized, or null while just browsing.</summary>
    public ProfileTile? ActiveTile { get; private set; }
    private ProfileTile? _activeTileOrigin;

    public ProfileTile? TileAt(int x, int y) =>
        _tiles.FirstOrDefault(tile => x >= tile.X && x < tile.X + tile.Width && y >= tile.Y && y < tile.Y + tile.Height);

    /// <summary>Rebases IsDirty's baseline onto the current layout, without discarding cursor/mode
    /// state the way reconstructing a new editor from Load() would. Call after a successful
    /// ProfileTileService.SaveAsync so Back right after Save does not still warn about "unsaved"
    /// changes that were, in fact, just saved.</summary>
    public void MarkSaved() => _originalTiles = _tiles.ToList();

    /// <summary>Feed one InputAction from the controller (or an equivalent keyboard binding) in.
    /// Returns true if the input was consumed by the editor and should not also move page focus.</summary>
    public bool HandleInput(InputAction action) => Mode switch
    {
        ProfileTileEditorMode.Browsing => HandleBrowsing(action),
        ProfileTileEditorMode.Holding => HandleHolding(action),
        ProfileTileEditorMode.Resizing => HandleResizing(action),
        _ => false
    };

    private bool HandleBrowsing(InputAction action)
    {
        switch (action)
        {
            case InputAction.Up or InputAction.Down or InputAction.Left or InputAction.Right:
                MoveCursor(action);
                return true;
            case InputAction.Accept:
                var target = TileAt(CursorX, CursorY);
                if (target is null) return false; // let empty-cell Accept fall through to "add tile" UI
                ActiveTile = target;
                _activeTileOrigin = target;
                Mode = ProfileTileEditorMode.Holding;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Adds a new tile of the given kind/size, placed at the cursor if that cell is free
    /// (so "add tile" while browsing an empty spot puts it right there, matching where the cursor
    /// visually is) or at the first free cell elsewhere on the grid otherwise, then immediately
    /// enters Holding on it so it can be repositioned without a second Accept. Returns null - and
    /// changes nothing - when the profile already has 40 tiles or the grid has no room left.</summary>
    public ProfileTile? AddTile(ProfileTileKind kind, int width, int height)
    {
        if (_tiles.Count >= ProfileTileGrid.MaxTiles) return null;

        // Use the canonical dashed UUID format accepted by both ProfileTileGrid.Validate and
        // grev.dad's UUID_RE. Passing it into FindFreePlacement avoids that helper's legacy
        // Guid "N" fallback ever leaking an invalid tile ID into a real editor flow.
        var tileId = Guid.NewGuid().ToString();
        var atCursor = new ProfileTile(tileId, kind, CursorX, CursorY, width, height);
        var placement =
            ProfileTileGrid.InBounds(atCursor) && !Blocked(atCursor)
                ? atCursor
                : ProfileTileGrid.FindFreePlacement(Obstacles, kind, width, height, tileId);
        if (placement is null) return null;

        _tiles.Add(placement);
        CursorX = placement.X;
        CursorY = placement.Y;
        ActiveTile = placement;
        _activeTileOrigin = placement;
        Mode = ProfileTileEditorMode.Holding;
        return placement;
    }

    /// <summary>Adds a live widget tile (a Text tile carrying the widget) the same way AddTile
    /// adds any tile: at the cursor when it fits, else the first free cell, then held.</summary>
    public ProfileTile? AddWidget(ProfileWidgetKind kind)
    {
        var info = ProfileWidgets.Info(kind);
        var added = AddTile(ProfileTileKind.Text, info.Width, info.Height) ?? AddTile(ProfileTileKind.Text, 2, 2);
        if (added is null) return null;
        var widget = added with { Title = info.Label, Widget = kind };
        ReplaceActiveTile(widget);
        _activeTileOrigin = widget;
        return widget;
    }

    private bool HandleHolding(InputAction action)
    {
        if (ActiveTile is null) { Mode = ProfileTileEditorMode.Browsing; return false; }
        switch (action)
        {
            case InputAction.Up or InputAction.Down or InputAction.Left or InputAction.Right:
                TryMoveHeldTile(action);
                return true;
            case InputAction.Accept:
                // Dropping is only ever onto an already-valid position (TryMoveHeldTile never
                // commits an overlapping/out-of-bounds move), so Accept just confirms it.
                ActiveTile = null;
                _activeTileOrigin = null;
                Mode = ProfileTileEditorMode.Browsing;
                return true;
            case InputAction.Back:
                RevertHeldTile();
                ActiveTile = null;
                _activeTileOrigin = null;
                Mode = ProfileTileEditorMode.Browsing;
                return true;
            default:
                return false;
        }
    }

    private bool HandleResizing(InputAction action)
    {
        if (ActiveTile is null) { Mode = ProfileTileEditorMode.Browsing; return false; }
        switch (action)
        {
            case InputAction.Up: return TryResize(heightDelta: -1);
            case InputAction.Down: return TryResize(heightDelta: +1);
            case InputAction.Left: return TryResize(widthDelta: -1);
            case InputAction.Right: return TryResize(widthDelta: +1);
            case InputAction.Accept:
                ActiveTile = null;
                _activeTileOrigin = null;
                Mode = ProfileTileEditorMode.Browsing;
                return true;
            case InputAction.Back:
                RevertHeldTile();
                ActiveTile = null;
                _activeTileOrigin = null;
                Mode = ProfileTileEditorMode.Browsing;
                return true;
            default:
                return false;
        }
    }

    /// <summary>Switches the currently-held tile into resize mode. Only valid while Holding.</summary>
    public bool BeginResize()
    {
        if (Mode != ProfileTileEditorMode.Holding || ActiveTile is null) return false;
        Mode = ProfileTileEditorMode.Resizing;
        return true;
    }

    /// <summary>Replaces the selected tile's content/style without changing its identity or grid
    /// selection state. The caller can edit text/media/style while the grid editor remains the
    /// single owner of position, size and selection.</summary>
    public bool UpdateActiveTile(ProfileTile updated)
    {
        if (ActiveTile is null || Mode == ProfileTileEditorMode.Browsing) return false;
        if (!string.Equals(updated.TileId, ActiveTile.TileId, StringComparison.OrdinalIgnoreCase)) return false;
        if (!ProfileTileGrid.InBounds(updated)) return false;
        if (Blocked(updated)) return false;
        ReplaceActiveTile(updated);
        return true;
    }

    /// <summary>Deletes the currently-held tile and returns to Browsing. Only valid while Holding -
    /// grev.dad's own tile settings only offer Remove once a tile is selected/open, not mid-resize,
    /// and this matches that.</summary>
    public bool RemoveActiveTile()
    {
        if (Mode != ProfileTileEditorMode.Holding || ActiveTile is null) return false;
        _tiles.RemoveAll(tile => tile.TileId == ActiveTile.TileId);
        ActiveTile = null;
        _activeTileOrigin = null;
        Mode = ProfileTileEditorMode.Browsing;
        return true;
    }

    /// <summary>Copies the currently-held tile's content and style into a new tile placed at the
    /// first free cell (same size, everything else - text, colours, media reference, font -
    /// carried over), and immediately holds the copy so it can be positioned without a second
    /// Accept. The original tile is left exactly where it was. Only valid while Holding, matching
    /// where Remove/BeginResize are valid - a duplicate needs a specific tile selected, not just a
    /// cursor position. Returns null - and changes nothing - when there is no free cell for the
    /// copy or the profile is already at MaxTiles.</summary>
    public ProfileTile? DuplicateActiveTile()
    {
        if (Mode != ProfileTileEditorMode.Holding || ActiveTile is null) return null;
        if (_tiles.Count >= ProfileTileGrid.MaxTiles) return null;

        var source = ActiveTile;
        var placement = ProfileTileGrid.FindFreePlacement(Obstacles, source.Kind, source.Width, source.Height, Guid.NewGuid().ToString());
        if (placement is null) return null;

        var duplicate = source with { TileId = placement.TileId, X = placement.X, Y = placement.Y };
        _tiles.Add(duplicate);
        CursorX = duplicate.X;
        CursorY = duplicate.Y;
        ActiveTile = duplicate;
        _activeTileOrigin = duplicate;
        return duplicate;
    }

    private void MoveCursor(InputAction direction)
    {
        var (dx, dy) = Delta(direction);
        CursorX = Math.Clamp(CursorX + dx, 0, ProfileTileGrid.Columns - 1);
        CursorY = Math.Clamp(CursorY + dy, 0, ProfileTileGrid.MaxGridY);
    }

    private void TryMoveHeldTile(InputAction direction)
    {
        if (ActiveTile is null) return;
        var (dx, dy) = Delta(direction);
        var candidate = ActiveTile with { X = ActiveTile.X + dx, Y = ActiveTile.Y + dy };
        if (!ProfileTileGrid.InBounds(candidate)) return;
        if (Blocked(candidate)) return;

        ReplaceActiveTile(candidate);
        CursorX = candidate.X;
        CursorY = candidate.Y;
    }

    private bool TryResize(int widthDelta = 0, int heightDelta = 0)
    {
        if (ActiveTile is null) return false;
        var candidate = ActiveTile with
        {
            Width = Math.Clamp(ActiveTile.Width + widthDelta, ProfileTileGrid.MinWidth, ProfileTileGrid.MaxWidth),
            Height = Math.Clamp(ActiveTile.Height + heightDelta, ProfileTileGrid.MinHeight, ProfileTileGrid.MaxHeight)
        };
        if (candidate == ActiveTile) return true; // clamped to a no-op edge; still consume the input
        if (!ProfileTileGrid.InBounds(candidate)) return true;
        if (Blocked(candidate)) return true;

        ReplaceActiveTile(candidate);
        return true;
    }

    private void RevertHeldTile()
    {
        if (_activeTileOrigin is null) return;
        ReplaceActiveTile(_activeTileOrigin);
    }

    private void ReplaceActiveTile(ProfileTile updated)
    {
        var index = _tiles.FindIndex(tile => ActiveTile is not null &&
            string.Equals(tile.TileId, ActiveTile.TileId, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) _tiles[index] = updated;
        ActiveTile = updated;
    }

    private static (int Dx, int Dy) Delta(InputAction direction) => direction switch
    {
        InputAction.Up => (0, -1),
        InputAction.Down => (0, 1),
        InputAction.Left => (-1, 0),
        InputAction.Right => (1, 0),
        _ => (0, 0)
    };
}
