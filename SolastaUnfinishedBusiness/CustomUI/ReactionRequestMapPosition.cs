using SolastaUnfinishedBusiness.Api.GameExtensions;
using TA;

namespace SolastaUnfinishedBusiness.CustomUI;

/// <summary>
///     The prompt asking a character's player for a place on the map while an action is running (a surge or a
///     teleport on somebody else's turn, a move that is part of the character's own action). It only borrows the look of a reaction: it runs a free "do nothing" action
///     and never uses the character's reaction. React opens the choice on the map
///     (<see cref="Models.MapPositionContext" />), Pass does without the place.
///     <para>
///         The whole answer travels as the one number the game sends with a reaction answer (the sub-option), so it
///         reaches every computer: see <see cref="TryPack" />. The game calls <see cref="SelectSubOption" /> with that
///         number on every computer before the request is processed; <see cref="Position" /> is only read after that.
///     </para>
/// </summary>
internal sealed class ReactionRequestMapPosition : ReactionRequest
{
    internal const string Name = "MapPosition";

    // The place is sent as cells away from the character, up to this many in each direction (60 feet, the longest
    // range that asks). 25 x 25 x 25 places x 2 is 31250. The number must stay below 32768: from there on the mod
    // reads it as an answer that spends a pact slot (PactChoiceContext.DecodeAnswer).
    private const int Reach = 12;
    private const int Side = (2 * Reach) + 1;
    private const int PlaceCount = Side * Side * Side;

    private readonly GuiCharacter _guiCharacter;
    private readonly int3 _origin;
    private readonly string _title;

    internal ReactionRequestMapPosition(
        CharacterActionParams reactionParams, FeatureDefinitionPower power, BaseDefinition feature)
        : base(Name, reactionParams)
    {
        Power = power;
        _guiCharacter = new GuiCharacter(reactionParams.ActingCharacter);
        _origin = reactionParams.ActingCharacter.LocationPosition;
        _title = feature.FormatTitle();
    }

    /// <summary>The power whose range and shape the map cursor aims with.</summary>
    internal FeatureDefinitionPower Power { get; }

    /// <summary>True once an answer with a place has arrived.</summary>
    internal bool HasPosition { get; private set; }

    /// <summary>The chosen cell.</summary>
    internal int3 Position { get; private set; }

    /// <summary>Whether an area was centered on a creature instead of standing on the ground.</summary>
    internal bool HasMagneticTargeting { get; private set; }

    /// <summary>
    ///     True for a hero during an enemy's turn that the player plays. The game counts the hero as the computer's then.
    /// </summary>
    internal bool IsLent { get; set; }

    /// <summary>True once the outcome was carried out, on every computer.</summary>
    internal bool Finished { get; set; }

    /// <summary>
    ///     True when the answer arrived while another request was on top of this one. The game only handles answers to
    ///     the request on top, so every computer keeps it until then.
    /// </summary>
    internal bool HasHeldAnswer { get; private set; }

    /// <summary>Whether the held answer has a place.</summary>
    internal bool HeldAnswerValidated { get; private set; }

    /// <summary>This computer only: React was pressed, so the choice is on the map now.</summary>
    internal bool IsOnMap { get; set; }

    /// <summary>This computer only: the answer was sent. It arrives later in multiplayer.</summary>
    internal bool IsSent { get; set; }

    /// <summary>This computer only: what the map cursor aims with. Never executed.</summary>
    internal CharacterActionParams CursorParams { get; set; }

    // a character who can't act anymore has no place to choose
    public override bool IsStillValid =>
        ServiceRepository.GetService<IGameLocationCharacterService>().ValidCharacters.Contains(Character) &&
        Character.RulesetCharacter is { IsDeadOrDyingOrUnconscious: false };

    /// <summary>Keeps an answer that can't be handled yet.</summary>
    internal void HoldAnswer(bool validated, int option)
    {
        HasHeldAnswer = true;
        HeldAnswerValidated = validated;

        if (validated)
        {
            SelectSubOption(option);
        }
    }

    /// <summary>Packs a place into the answer's number. False when it is too far away to fit.</summary>
    internal bool TryPack(int3 position, bool hasMagneticTargeting, out int packed)
    {
        var x = position.x - _origin.x + Reach;
        var y = position.y - _origin.y + Reach;
        var z = position.z - _origin.z + Reach;

        packed = x + (Side * y) + (Side * Side * z) + (hasMagneticTargeting ? PlaceCount : 0);

        return x is >= 0 and < Side && y is >= 0 and < Side && z is >= 0 and < Side;
    }

    /// <summary>
    ///     Called by the game on every computer with the number sent with the answer. Anything out of range is
    ///     ignored, which leaves the request without a place.
    /// </summary>
    public override void SelectSubOption(int option)
    {
        if (option is < 0 or >= 2 * PlaceCount)
        {
            return;
        }

        var place = option % PlaceCount;

        Position = _origin + new int3(
            (place % Side) - Reach,
            (place / Side % Side) - Reach,
            (place / (Side * Side)) - Reach);
        HasMagneticTargeting = option >= PlaceCount;
        HasPosition = true;
    }

    public override string FormatTitle()
    {
        return _title;
    }

    public override string FormatDescription()
    {
        return Gui.Format("Reaction/&MapPositionDescription", _guiCharacter.Name, _title);
    }

    public override string FormatReactTitle()
    {
        return Gui.Localize("Reaction/&MapPositionReactTitle");
    }

    public override string FormatReactDescription()
    {
        return Gui.Localize("Reaction/&MapPositionReactDescription");
    }
}
