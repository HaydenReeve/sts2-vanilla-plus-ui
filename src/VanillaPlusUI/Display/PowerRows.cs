using System;
using System.Collections.Generic;

using Godot;

using HarmonyLib;

using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Nodes.Combat;

namespace VanillaPlusUI.Display;

/// <summary>
///     The game's own power icons under a health bar, smaller and in columns that fit under it. Every
///     icon stays a child of the game's container, which adds and frees it as always, so this only
///     moves and resizes.
/// </summary>
internal sealed class PowerRows
{
    private const float ICON = 32f;
    private const float GAME_ICON = 40f;
    private const float INDENT = 3f;

    /// <summary>
    ///     How far below the top of the bar the first row is.
    /// </summary>
    private const float DOWN = 19f;

    /// <summary>
    ///     How much of the bar's right end stays clear for the shield, which narrows at this height.
    /// </summary>
    private const float SHIELD = 9f;

    private static readonly Vector2 step = new(38f, 40f);
    private static readonly Vector2 gameStep = new(48f, 40f);

    /// <summary>
    ///     Where the label of a number starts, from its icon's lower right corner. The label is wide, and
    ///     its number ends 4 pixels past the corner.
    /// </summary>
    private static readonly Vector2 numberFrom = new(-96f, -19f);

    private static readonly AccessTools.FieldRef<NPowerContainer, List<NPower>> nodesOf
        = AccessTools.FieldRefAccess<NPowerContainer, List<NPower>>("_powerNodes");

    private readonly NHealthBar bar;

    /// <summary>The game's container of the icons.</summary>
    public NPowerContainer Container { get; }

    /// <summary>
    ///     Follows the icons in <paramref name="container"/>, which go under <paramref name="bar"/>.
    /// </summary>
    public PowerRows(NHealthBar bar, NPowerContainer container)
    {
        this.bar = bar;
        Container = container;
    }

    /// <summary>
    ///     Returns the place of the icon with <paramref name="index"/>, from the corner of a bar that is
    ///     <paramref name="width"/> wide.
    /// </summary>
    public static Vector2 PlaceOf(int index, float width)
    {
        int columns = Math.Max(1, (int)((((width - INDENT - SHIELD - ICON) + 0.5f) / step.X) + 1f));
        return new Vector2(INDENT, DOWN) + (step * new Vector2I(index % columns, index / columns));
    }

    /// <summary>
    ///     Sets every icon out, after the game has.
    /// </summary>
    public void Arrange()
    {
        Vector2 corner = (bar.Position + bar.HpBarContainer.Position) - Container.Position;
        int index = 0;

        foreach (NPower node in nodesOf(Container))
        {
            Shape(node, ICON, step);
            node.Position = corner + PlaceOf(index++, bar.HpBarContainer.Size.X);
        }
    }

    /// <summary>
    ///     Gives every icon back its size, and has the game set them out.
    /// </summary>
    public void PutBack()
    {
        foreach (NPower node in nodesOf(Container))
            Shape(node, GAME_ICON, gameStep);

        Container.Call("UpdatePositions");
    }

    /// <summary>
    ///     Makes the icon of <paramref name="node"/> <paramref name="side"/> wide and tall, and the area
    ///     that the mouse can point at <paramref name="area"/>. The game animates the icon's place and
    ///     scale, so neither changes.
    /// </summary>
    private static void Shape(NPower node, float side, Vector2 area)
    {
        // Each shape has an area of its own, so an icon with this one has the rest of it too.
        if (node.CustomMinimumSize == area)
            return;

        TextureRect icon = node.GetNode<TextureRect>("%Icon");
        icon.Size = Vector2.One * side;
        icon.PivotOffset = Vector2.One * (side / 2f);
        Node2D flash = node.GetNode<Node2D>("%PowerFlash");
        flash.Position = Vector2.One * (side / 2f);
        flash.Scale = Vector2.One * (side / GAME_ICON);

        node.GetNode<MegaLabel>("%AmountLabel").Position = (Vector2.One * side) + numberFrom;

        node.CustomMinimumSize = area;
        node.Size = area;
    }
}
