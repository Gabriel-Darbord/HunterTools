using System.Collections.Concurrent;
using System.Numerics;
using ImGuiNET;
using SharpPluginLoader.Core.Entities;

namespace HunterTools;

// Controls in SharpPluginLoader's own menu (F9 by default, which also shows
// the mouse cursor). ImGui runs on the render thread: the menu only queues
// requests, and OnUpdate carries them out on the game thread under the lock.
public sealed partial class Plugin
{
    private sealed record MenuState(string Target, float HealthPercent, bool Frozen, Vector3? Position);
    private volatile MenuState _menu = new("", float.NaN, false, null);
    private readonly ConcurrentQueue<Action<Player>> _requests = new();
    private float _healthPercent = 50;
    private volatile string? _clipboard;

    private void RunRequests(Player? player)
    {
        while (_requests.TryDequeue(out var request))
            if (player is not null) request(player);
    }

    private void PublishMenu(Player? player)
    {
        var target = player is null ? null : TargetMonster(player);
        float health = target is null ? float.NaN : SafeHealth(target), max = target?.MaxHealth ?? float.NaN;
        _menu = new MenuState(target is null ? "" : MonsterName(target), max > 0 ? health / max * 100 : float.NaN,
            target is not null && _frozen.ContainsKey(target.Instance), player is null ? null : CopyPosition(player));
    }

    // In freecam the copied position is the camera's, the place Ctrl+T moves the hunter to.
    private Vector3 CopyPosition(Player player) => _freecam is { } cam ? cam.Eye : player.Position;

    private void RequestCopy(Player player)
    {
        var text = ToolRules.FormatPosition(CopyPosition(player));
        _clipboard = text;
        Say($"Copied {(_freecam is null ? "hunter" : "camera")} position: {text}");
    }

    public void OnImGuiRender()
    {
        var menu = _menu;
        ImGui.TextUnformatted(menu.Position is { } p ? $"Position: {ToolRules.FormatPosition(p)}" : "Position: no hunter");
        ImGui.SameLine();
        if (ImGui.Button("Copy##position")) _requests.Enqueue(RequestCopy);

        ImGui.Separator();
        if (menu.Target.Length == 0) ImGui.TextUnformatted("No monster.");
        else
        {
            ImGui.TextUnformatted($"Target: {menu.Target}, {menu.HealthPercent:0}% health{(menu.Frozen ? ", frozen" : "")}");
            ImGui.SliderFloat("Health %", ref _healthPercent, 1, 100, "%.0f");
            ImGui.SameLine();
            var percent = _healthPercent;
            if (ImGui.Button("Set")) _requests.Enqueue(player => SetTargetHealth(player, (_, max) => ToolRules.HealthAt(max, percent), "set"));
            if (ImGui.Button(menu.Frozen ? "Unfreeze" : "Freeze")) _requests.Enqueue(ToggleFreeze);
            ImGui.SameLine();
            if (ImGui.Button("Kill")) _requests.Enqueue(KillTarget);
        }
        if (ImGui.Button("Next target")) _requests.Enqueue(NextTarget);

        ImGui.Separator();
        ImGui.TextUnformatted("Monster speed:");
        foreach (var step in ToolRules.SpeedSteps)
        {
            ImGui.SameLine();
            var label = step == 1 ? "normal" : $"x{step:0.##}";
            if (ImGui.RadioButton(label, MathF.Abs(_monsterSpeed - step) < .001f)) _requests.Enqueue(_ => SetMonsterSpeed(step));
        }
        bool stamina = _stamina, hitboxes = _hitboxes;
        if (ImGui.Checkbox("Infinite stamina", ref stamina)) _requests.Enqueue(_ => ToggleStamina());
        if (ImGui.Checkbox("Hitboxes", ref hitboxes)) _requests.Enqueue(_ => ToggleHitboxes());
    }
}
