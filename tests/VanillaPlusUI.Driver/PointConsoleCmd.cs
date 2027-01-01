using System.Collections.Generic;
using System.Globalization;
using System.Linq;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.DevConsole;
using MegaCrit.Sts2.Core.DevConsole.ConsoleCommands;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Rooms;

namespace VanillaPlusUI.Driver;

/// <summary>
///     Tells the game that the mouse is over something, or that a controller has its focus, without
///     moving either. It looks for what the mouse would find at that place, as the engine does.
/// </summary>
public sealed class PointConsoleCmd : AbstractConsoleCmd
{
    private static NMultiplayerPlayerState? focused;
    private static NHandCardHolder? hovered;
    private static (Control Control, StringName Leaves)? pointed;

    /// <inheritdoc/>
    public override string CmdName => "point";

    /// <inheritdoc/>
    public override string Args =>
        "<at <creature> <right:float> <down:float>|focus <creature>|player <row>|card <card>|hold <card>|away>";

    /// <inheritdoc/>
    public override string Description =>
        "Points at a place, measured from the right end of a creature's health bar, or at a card in your hand.";

    /// <inheritdoc/>
    public override bool IsNetworked => true;

    /// <inheritdoc/>
    public override CmdResult Process(Player? issuingPlayer, string[] args)
    {
        if (!LocalContext.IsMe(issuingPlayer))
            return new CmdResult(true, "Left this copy alone.");

        if (NCombatRoom.Instance is not
                { } room
            || NPlayerHand.Instance is not
                { } hand)
            return new CmdResult(false, "This needs a fight.");

        if (args is ["away"])
        {
            Leave();
            hand.CancelAllCardPlay();
            hovered?.Call("OnUnfocus");
            hovered = null;
            return new CmdResult(true, "Pointing at nothing.");
        }

        if (args.Length < 2 || !int.TryParse(args[1], out int place))
            return new CmdResult(false, $"Usage: {CmdName} {Args}");

        Creature? creature = issuingPlayer?.Creature.CombatState?.Creatures.ElementAtOrDefault(place);
        NCreature? node = room.GetCreatureNode(creature);

        switch (args)
        {
            case ["at", _, { } right, { } down] when node is not null:
                Leave();
                return At(room, node, Number(right), Number(down));

            case ["focus", _] when node is not null:
                Leave();
                SetInput(InputType.Controller);
                return Enter(node.Hitbox, Control.SignalName.FocusEntered, Control.SignalName.FocusExited);

            case ["player", _] when Rows().ElementAtOrDefault(place) is
                { } row:
                Leave();
                row.Call("OnFocus", row.Hitbox);
                focused = row;
                return new CmdResult(true, $"Pointing at row {place} of the co-op list.");

            case ["card" or "hold", _] when hand.ActiveHolders.ElementAtOrDefault(place) is
                { } holder:
                Hover(holder);
                if (args[0] == "hold")
                    AccessTools.Method(typeof(NPlayerHand), "StartCardPlay").Invoke(hand, [holder, true]);

                return new CmdResult(true, $"{args[0]} {holder.CardModel?.Id}.");

            default:
                return new CmdResult(false, $"Usage: {CmdName} {Args}");
        }
    }

    /// <summary>
    ///     Points at what lies <paramref name="right"/> of the end of the health bar of
    ///     <paramref name="node"/>, and <paramref name="down"/> from its top.
    /// </summary>
    private static CmdResult At(Node room, NCreature node, float right, float down)
    {
        Control bar = node.GetNode<NHealthBar>("%HealthBar/%HealthBar").HpBarContainer;
        return Under(room, bar.GetGlobalTransformWithCanvas() * new Vector2(bar.Size.X + right, down)) is
            { } control
            ? Enter(control, Control.SignalName.MouseEntered, Control.SignalName.MouseExited)
            : new CmdResult(true, "Nothing is there.");
    }

    /// <summary>
    ///     Points at the card in <paramref name="holder"/>. The game hears of it in the same frame as of
    ///     the end of the last one.
    /// </summary>
    private static void Hover(NHandCardHolder holder)
    {
        Leave();
        hovered?.Call("OnUnfocus");
        holder.Call("OnFocus");
        hovered = holder;
    }

    private static CmdResult Enter(Control control, StringName enters, StringName leaves)
    {
        control.EmitSignal(enters);
        pointed = (control, leaves);
        return new CmdResult(true, $"Pointing at {control.GetPath()}.");
    }

    private static void Leave()
    {
        if (pointed is var (control, leaves) && GodotObject.IsInstanceValid(control))
            control.EmitSignal(leaves);

        if (focused is not null && GodotObject.IsInstanceValid(focused))
            focused.Call("OnUnfocus", focused.Hitbox);

        focused = null;
        pointed = null;
        SetInput(InputType.MouseAndKeyboard);
    }

    private static IEnumerable<NMultiplayerPlayerState> Rows()
    {
        return NRun.Instance!.GlobalUi.MultiplayerPlayerContainer.GetChildren().OfType<NMultiplayerPlayerState>();
    }

    internal static void SetInput(InputType type)
    {
        Traverse.Create(NControllerManager.Instance).Property("InputType").SetValue(type);
    }

    /// <summary>
    ///     Returns the control that the engine finds at <paramref name="point"/>: the last one drawn that
    ///     doesn't let the mouse through.
    /// </summary>
    private static Control? Under(Node node, Vector2 point)
    {
        if (node is CanvasItem
            {
                Visible: false,
            })
            return null;

        IEnumerable<Node> children = node.GetChildren().AsEnumerable().Reverse();
        return children.Select(c => Under(c, point)).FirstOrDefault(c => c is not null)
            ?? (node is Control
                {
                    MouseFilter: not Control.MouseFilterEnum.Ignore,
                } control
                && new Rect2(Vector2.Zero, control.Size).HasPoint(
                    control.GetGlobalTransformWithCanvas().AffineInverse() * point
                )
                    ? control
                    : null);
    }

    private static float Number(string text)
    {
        return float.Parse(text, CultureInfo.InvariantCulture);
    }
}
