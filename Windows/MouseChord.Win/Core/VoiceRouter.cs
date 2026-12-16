namespace MouseChord.Win.Core;

public enum TriggerKind
{
    RightAlt,
    MiddleButton
}

public enum RouterState
{
    Idle,
    Pending,
    Holding,
    HandsFree,
    DrainingRelease
}

public enum RouterActionKind
{
    OpenBridge,
    PlayStartCue,
    PlayEndCue,
    TapClickChord,
    BeginHoldChord,
    EndHoldChord,
    FinalizeBridge,
    CancelBridge
}

public readonly record struct RouterAction(RouterActionKind Kind, Chord? Chord = null);

public sealed class VoiceRouter
{
    private const ushort VkEscape = 0x1B;
    private const long MaxHoldMs = 180_000;
    private const long UnconfirmedHandsFreeTimeoutMs = 2_500;

    private Config _config;
    private Chord _clickChord;
    private Chord _holdChord;

    private TriggerKind? _activeTrigger;
    private long _deadlineMs;
    private long _holdStartedMs;
    private long _handsFreeStartedMs;
    private bool _handsFreeConfirmed;
    private bool _bridgeArmed;
    private readonly HashSet<ushort> _suppressedKeyUps = [];

    public RouterState State { get; private set; } = RouterState.Idle;
    public bool BridgeActive => _bridgeArmed;
    public TriggerKind? ActiveTrigger => _activeTrigger;
    public TriggerKind? LastTrigger { get; private set; }

    public VoiceRouter(Config config)
    {
        _config = config.Clone();
        _clickChord = new Chord(_config.ClickChord);
        _holdChord = new Chord(_config.HoldChord);
    }

    public void UpdateConfig(Config config)
    {
        _config = config.Clone();
        _clickChord = new Chord(_config.ClickChord);
        _holdChord = new Chord(_config.HoldChord);
    }

    public bool IsTriggerEnabled(TriggerKind trigger) => trigger switch
    {
        TriggerKind.RightAlt => _config.EnableRightAlt,
        TriggerKind.MiddleButton => _config.EnableMiddleButton,
        _ => false
    };

    public (bool Swallow, List<RouterAction> Actions) OnTriggerDown(TriggerKind trigger, long nowMs, bool isUuMacActive)
    {
        var actions = new List<RouterAction>();
        if (!IsTriggerEnabled(trigger))
            return (false, actions);

        // Ignore auto-repeat while the same trigger is already down
        if ((State is RouterState.Pending or RouterState.Holding or RouterState.DrainingRelease)
            && _activeTrigger == trigger)
        {
            return (true, actions);
        }

        // If already in HandsFree mode, pressing either trigger immediately stops and commits!
        if (State == RouterState.HandsFree)
        {
            State = RouterState.DrainingRelease;
            _activeTrigger = trigger;
            LastTrigger = trigger;
            actions.Add(new(RouterActionKind.TapClickChord, _clickChord));
            actions.Add(new(RouterActionKind.PlayEndCue));
            if (_bridgeArmed)
            {
                actions.Add(new(RouterActionKind.FinalizeBridge));
                _bridgeArmed = false;
            }
            return (true, actions);
        }

        // Ignore second trigger while another trigger is already pending/holding
        if (State != RouterState.Idle)
            return (true, actions);

        _activeTrigger = trigger;
        LastTrigger = trigger;
        _bridgeArmed = isUuMacActive && _config.EnableUuMacBridge;

        switch (_config.Mode)
        {
            case VoiceMode.Hold:
                State = RouterState.Holding;
                _holdStartedMs = nowMs;
                if (_bridgeArmed)
                    actions.Add(new(RouterActionKind.OpenBridge));
                actions.Add(new(RouterActionKind.PlayStartCue));
                actions.Add(new(RouterActionKind.BeginHoldChord, _holdChord));
                break;

            case VoiceMode.Toggle:
                State = RouterState.Pending;
                _deadlineMs = long.MaxValue;
                break;

            default: // Both
                State = RouterState.Pending;
                _deadlineMs = nowMs + _config.ThresholdMs;
                break;
        }

        return (true, actions);
    }

    public (bool Swallow, List<RouterAction> Actions) OnTriggerUp(TriggerKind trigger, long nowMs)
    {
        var actions = new List<RouterAction>();
        if (_activeTrigger != trigger)
        {
            // If trigger is enabled, still swallow orphan up if we never saw down? No, pass through unless we own it.
            return (false, actions);
        }

        _activeTrigger = null;

        switch (State)
        {
            case RouterState.DrainingRelease:
                State = RouterState.Idle;
                return (true, actions);

            case RouterState.Pending:
                // Short click -> start HandsFree mode!
                State = RouterState.HandsFree;
                _handsFreeStartedMs = nowMs;
                _handsFreeConfirmed = false;
                if (_bridgeArmed)
                    actions.Add(new(RouterActionKind.OpenBridge));
                actions.Add(new(RouterActionKind.PlayStartCue));
                actions.Add(new(RouterActionKind.TapClickChord, _clickChord));
                return (true, actions);

            case RouterState.Holding:
                State = RouterState.Idle;
                actions.Add(new(RouterActionKind.EndHoldChord, _holdChord));
                actions.Add(new(RouterActionKind.PlayEndCue));
                if (_bridgeArmed)
                {
                    actions.Add(new(RouterActionKind.FinalizeBridge));
                    _bridgeArmed = false;
                }
                return (true, actions);

            default:
                State = RouterState.Idle;
                return (true, actions);
        }
    }

    public List<RouterAction> OnTimerTick(long nowMs)
    {
        var actions = new List<RouterAction>();

        if (State == RouterState.Pending)
        {
            if (_config.Mode == VoiceMode.Both && nowMs >= _deadlineMs)
            {
                State = RouterState.Holding;
                _holdStartedMs = nowMs;
                if (_bridgeArmed)
                    actions.Add(new(RouterActionKind.OpenBridge));
                actions.Add(new(RouterActionKind.PlayStartCue));
                actions.Add(new(RouterActionKind.BeginHoldChord, _holdChord));
            }
        }
        else if (State == RouterState.Holding)
        {
            if (nowMs - _holdStartedMs >= MaxHoldMs)
            {
                _activeTrigger = null;
                State = RouterState.Idle;
                actions.Add(new(RouterActionKind.EndHoldChord, _holdChord));
                actions.Add(new(RouterActionKind.PlayEndCue));
                if (_bridgeArmed)
                {
                    actions.Add(new(RouterActionKind.FinalizeBridge));
                    _bridgeArmed = false;
                }
            }
        }
        else if (State == RouterState.HandsFree)
        {
            if (!_handsFreeConfirmed && nowMs - _handsFreeStartedMs >= UnconfirmedHandsFreeTimeoutMs)
            {
                State = RouterState.Idle;
                if (_bridgeArmed)
                {
                    actions.Add(new(RouterActionKind.CancelBridge));
                    _bridgeArmed = false;
                }
            }
        }

        return actions;
    }

    public (bool Swallow, List<RouterAction> Actions) OnOtherKeyDown(ushort vk, bool isModifier, long nowMs)
    {
        var actions = new List<RouterAction>();

        if (State == RouterState.Pending && vk == VkEscape)
        {
            State = RouterState.DrainingRelease;
            _bridgeArmed = false;
            return (true, actions);
        }

        if (State != RouterState.HandsFree)
            return (false, actions);

        // Esc cancels HandsFree cleanly: let Esc reach WeType so WeType aborts without emitting text.
        if (vk == VkEscape)
        {
            State = RouterState.Idle;
            if (_bridgeArmed)
            {
                actions.Add(new(RouterActionKind.CancelBridge));
                _bridgeArmed = false;
            }
            return (false, actions);
        }

        // Pure modifiers alone (Ctrl/Shift/Alt/Win) do not end HandsFree.
        if (isModifier)
            return (false, actions);

        if (!_config.AnyKeyStopsHandsFree)
            return (false, actions);

        // Any non-modifier key (including Enter/Space/letters) finishes HandsFree cleanly
        // WITHOUT leaking Enter/Space/characters into the target app!
        _suppressedKeyUps.Add(vk);
        State = RouterState.Idle;
        actions.Add(new(RouterActionKind.TapClickChord, _clickChord));
        actions.Add(new(RouterActionKind.PlayEndCue));
        if (_bridgeArmed)
        {
            actions.Add(new(RouterActionKind.FinalizeBridge));
            _bridgeArmed = false;
        }
        return (true, actions);
    }

    public bool OnOtherKeyUp(ushort vk) => _suppressedKeyUps.Remove(vk);

    public void OnWeTypeRecordingObserved(bool active)
    {
        if (State == RouterState.HandsFree && active)
            _handsFreeConfirmed = true;
    }

    public List<RouterAction> OnWeTypeSessionEndedExternally()
    {
        var actions = new List<RouterAction>();
        if (State == RouterState.HandsFree && _handsFreeConfirmed)
        {
            State = RouterState.Idle;
            _handsFreeConfirmed = false;
            actions.Add(new(RouterActionKind.PlayEndCue));
            if (_bridgeArmed)
            {
                actions.Add(new(RouterActionKind.FinalizeBridge));
                _bridgeArmed = false;
            }
        }
        return actions;
    }

    public List<RouterAction> ForceReset()
    {
        var actions = new List<RouterAction>();
        if (State == RouterState.Holding)
            actions.Add(new(RouterActionKind.EndHoldChord, _holdChord));
        if (_bridgeArmed)
            actions.Add(new(RouterActionKind.CancelBridge));

        State = RouterState.Idle;
        _activeTrigger = null;
        _bridgeArmed = false;
        _handsFreeConfirmed = false;
        _suppressedKeyUps.Clear();
        return actions;
    }
}
