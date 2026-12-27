using System.Numerics;
using Avalonia;
using Avalonia.Media;

namespace GA.Playground;

/// <summary>
/// Draws the creatures as animals: the skin is one outline that bends with the bones, limbs have muscles, and everything
/// is layered far limbs, body, near limbs. Relies on the order in which <see cref="RunningProblem"/> adds the segments.
/// </summary>
internal static class CreatureRenderer
{
    private static IBrush Solid(string color, double opacity = 1) => new SolidColorBrush(Color.Parse(color), opacity).ToImmutable();

    /// <summary>Lit from above.</summary>
    private static IBrush Shaded(string top, string bottom) => new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse(top), 0.15), new GradientStop(Color.Parse(bottom), 1)],
    }.ToImmutable();

    private static IPen Line(string color, double width) =>
        new Pen(new SolidColorBrush(Color.Parse(color)), width, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round).ToImmutable();

    private static readonly IBrush Shadow = Solid("#0F172A", 0.16);
    private static readonly IBrush Dark = Solid("#17130F"), Glint = Solid("#FFFFFF", 0.9);

    // Outlines are drawn below the fill, so only their outer half shows
    private static readonly IPen CheetahLine = Line("#7A4E16", 3), HumanLine = Line("#4A3427", 3), ClothLine = Line("#14213D", 3),
        OstrichLine = Line("#0B0F17", 3), SkinLine = Line("#6B4438", 3), KangarooLine = Line("#5A2C14", 3), PlumeLine = Line("#94A3B8", 2.4);

    private static readonly IBrush CheetahCoat = Shaded("#EDB454", "#D8963A"), CheetahNear = Solid("#E9AE4E"), CheetahFar = Solid("#A8702B"),
        CheetahBelly = Solid("#FBEBC8", 0.9), CheetahSpot = Solid("#33200E", 0.85), CheetahFarSpot = Solid("#33200E", 0.5);

    private static readonly IBrush Skin = Shaded("#EDBB95", "#DDA27A"), SkinFar = Solid("#B27D5B"), Shirt = Shaded("#3B82F6", "#1D4ED8"),
        Stripe = Solid("#DBEAFE", 0.9), Shorts = Solid("#1E293B"), ShortsFar = Solid("#121A29"), Hair = Solid("#3B2314"),
        Shoe = Solid("#EF4444"), ShoeFar = Solid("#8F1D1D"), Sole = Solid("#F8FAFC"), SoleFar = Solid("#A3ACB9");

    private static readonly IBrush Plumage = Shaded("#3A4252", "#161B26"), Wing = Shaded("#4B5568", "#262D3B"), Plume = Shaded("#FFFFFF", "#CBD5E1"),
        BirdSkin = Solid("#DDA08C"), BirdSkinFar = Solid("#9A6657"), BirdNeck = Shaded("#D9A394", "#C08474"), Beak = Solid("#E8A33D");

    private static readonly IBrush KangarooCoat = Shaded("#CF7B48", "#AF5B2C"), KangarooNear = Solid("#C86F3D"), KangarooFar = Solid("#833F1D"),
        KangarooBelly = Solid("#F1DCC0", 0.9), KangarooPaw = Solid("#4A2412"), KangarooPawFar = Solid("#321608"), KangarooEar = Solid("#EBB79A");

    public static void Draw(DrawingContext context, Ragdoll body, Func<Vector2, Point> toScreen, double scale)
    {
        var ink = new Ink(context, toScreen, scale);
        var bones = body.Pose;
        DrawShadow(ink, body, bones);
        switch ((CreatureSpecies)body.SpeciesId)
        {
            case CreatureSpecies.Cheetah: DrawCheetah(ink, bones); break;
            case CreatureSpecies.Human: DrawHuman(ink, bones); break;
            case CreatureSpecies.Ostrich: DrawOstrich(ink, bones); break;
            case CreatureSpecies.Kangaroo: DrawKangaroo(ink, bones); break;
        }
    }

    /// <summary>Shrinks while the creature is in the air.</summary>
    private static void DrawShadow(in Ink ink, Ragdoll body, ReadOnlySpan<RagdollSegment> bones)
    {
        float left = float.MaxValue, right = float.MinValue, low = float.MaxValue;
        foreach (ref readonly var s in bones)
        {
            if (s.Kind is SegmentKind.Tail or SegmentKind.Head or SegmentKind.Neck) continue;
            var (a, b) = (s.StartPoint, s.EndPoint);
            left = MathF.Min(left, MathF.Min(a.X, b.X));
            right = MathF.Max(right, MathF.Max(a.X, b.X));
            low = MathF.Min(low, MathF.Min(a.Y - s.StartRadius, b.Y - s.EndRadius));
        }
        float x = (left + right) * 0.5f, ground = body.Ground.Height(x);
        float size = 1f / (1f + 2.5f * MathF.Max(0, low - ground));
        ink.Ellipse(Shadow, new(x, ground - 0.015f), (right - left) * 0.55f * size, 0.035f * size);
    }

    private static void DrawCheetah(in Ink ink, ReadOnlySpan<RagdollSegment> b)
    {
        ref readonly var loin = ref b[0];
        ref readonly var chest = ref b[1];
        ref readonly var neck = ref b[2];
        ref readonly var head = ref b[3];

        CheetahLeg(ink, b.Slice(15, 3), hind: true, CheetahFar, CheetahFarSpot);
        CheetahLeg(ink, b.Slice(9, 3), hind: false, CheetahFar, CheetahFarSpot);

        var tail = new Shape(ink);
        tail.Ribbon([At(loin, -0.7f, 0.03f), b[4].StartPoint, b[5].StartPoint, b[5].EndPoint], [0.05f, 0.036f, 0.028f, 0.026f]);
        tail.Draw(CheetahCoat, CheetahLine);
        foreach (float t in (ReadOnlySpan<float>)[-0.2f, 0.15f, 0.45f]) // rings, then a dark tip
            ink.Stroke(CheetahSpot, At(b[5], t, 0.024f), At(b[5], t, -0.024f), 0.03f);
        ink.Ellipse(CheetahSpot, b[5].EndPoint, 0.026f, 0.026f);

        var ears = new Shape(ink);
        ears.Limb(In(head, -0.055f, 0.045f), In(head, -0.075f, 0.082f), 0.026f, 0.017f);
        ears.Draw(CheetahFar, CheetahLine);

        var skin = new Shape(ink);
        skin.Blob([
            At(loin, -1.12f, 0f), At(loin, -0.92f, 0.085f), At(loin, -0.35f, 0.098f), At(loin, 0.45f, 0.09f), At(chest, -0.35f, 0.10f),
            At(chest, 0.45f, 0.125f), At(neck, -0.5f, 0.075f), At(neck, 0.5f, 0.058f), In(head, -0.06f, 0.058f),
            In(head, -0.05f, -0.045f), At(neck, 0.35f, -0.062f), At(neck, -0.65f, -0.10f), At(chest, 0.95f, -0.10f),
            At(chest, 0.45f, -0.165f), At(chest, -0.35f, -0.155f), At(loin, 0.45f, -0.10f), At(loin, -0.35f, -0.075f), At(loin, -0.95f, -0.10f)]);
        skin.Blob([
            In(head, -0.10f, 0.01f), In(head, -0.065f, 0.06f), In(head, -0.01f, 0.066f), In(head, 0.04f, 0.038f), In(head, 0.085f, 0.022f),
            In(head, 0.10f, -0.005f), In(head, 0.085f, -0.035f), In(head, 0.03f, -0.05f), In(head, -0.05f, -0.055f)]);
        skin.Draw(CheetahCoat, CheetahLine);

        using (skin.Clip())
        {
            var pale = new Shape(ink);
            pale.Ribbon([At(loin, -0.6f, -0.115f), At(loin, 0.6f, -0.12f), At(chest, -0.2f, -0.165f), At(chest, 0.7f, -0.15f), At(neck, 0.1f, -0.09f), In(head, -0.03f, -0.065f)],
                [0.03f, 0.035f, 0.045f, 0.045f, 0.032f, 0.02f]);
            pale.Limb(In(head, 0.05f, -0.04f), In(head, 0.09f, -0.03f), 0.025f, 0.022f);
            pale.Draw(CheetahBelly, null);
            CheetahSpots(ink, loin, 0);
            CheetahSpots(ink, chest, 7);
            for (int i = 0; i < 5; i++) ink.Ellipse(CheetahSpot, At(neck, -0.7f + i * 0.33f, i % 2 == 0 ? 0.03f : -0.012f), 0.010f, 0.009f);
        }

        ink.Ellipse(Dark, In(head, 0.095f, 0.008f), 0.014f, 0.012f);
        ink.Ellipse(Dark, In(head, 0.022f, 0.022f), 0.012f, 0.012f);
        ink.Ellipse(Glint, In(head, 0.026f, 0.027f), 0.004f, 0.004f);
        ink.Stroke(Dark, In(head, 0.028f, 0.012f), In(head, 0.058f, -0.032f), 0.008f); // tear mark
        ears = new Shape(ink);
        ears.Limb(In(head, -0.04f, 0.045f), In(head, -0.052f, 0.082f), 0.027f, 0.018f);
        ears.Draw(CheetahNear, CheetahLine);

        CheetahLeg(ink, b.Slice(12, 3), hind: true, CheetahNear, CheetahSpot);
        CheetahLeg(ink, b.Slice(6, 3), hind: false, CheetahNear, CheetahSpot);
    }

    private static void CheetahSpots(in Ink ink, in RagdollSegment s, int seed)
    {
        for (int row = 0; row < 4; row++)
            for (int i = 0; i < 6; i++)
            {
                float jitter = ((i * 5 + row * 3 + seed) % 7 - 3) * 0.006f;
                float size = 0.0105f + (i * 3 + row + seed) % 3 * 0.0018f;
                ink.Ellipse(CheetahSpot, At(s, -1f + (i + (row & 1) * 0.5f) * 0.36f, 0.078f - row * 0.042f + jitter), size * 1.15f, size);
            }
    }

    private static void CheetahLeg(in Ink ink, ReadOnlySpan<RagdollSegment> leg, bool hind, IBrush coat, IBrush spot)
    {
        Vector2 a = leg[0].StartPoint, knee = leg[1].StartPoint, ankle = leg[2].StartPoint, paw = leg[2].EndPoint;
        var shape = new Shape(ink);
        if (hind)
        {
            shape.Limb(a, knee, 0.092f, 0.048f, 0.075f, 0.085f);
            shape.Limb(knee, ankle, 0.048f, 0.021f, 0.030f, 0.046f);
        }
        else
        {
            shape.Limb(a, knee, 0.070f, 0.040f, 0.055f, 0.062f);
            shape.Limb(knee, ankle, 0.040f, 0.023f, 0.034f, 0.030f);
        }
        shape.Limb(ankle, paw, 0.021f, 0.024f);
        shape.Limb(paw, paw + Up(leg[2]) * 0.030f + leg[2].Axis * 0.018f, 0.029f, 0.021f);
        shape.Draw(coat, CheetahLine);
        for (int i = 0; i < 5; i++)
            ink.Ellipse(spot, At(leg[0], -0.55f + i * 0.33f, (i % 2 == 0 ? 0.022f : -0.022f) * (hind ? 1.3f : 0.9f)), 0.011f, 0.010f);
        for (int i = 0; i < 3; i++)
            ink.Ellipse(spot, At(leg[1], -0.7f + i * 0.45f, i % 2 == 0 ? 0.010f : -0.008f), 0.008f, 0.008f);
    }

    private static void DrawHuman(in Ink ink, ReadOnlySpan<RagdollSegment> b)
    {
        ref readonly var torso = ref b[0];
        var head = b[1];

        HumanArm(ink, b.Slice(10, 2), SkinFar);
        HumanLeg(ink, b.Slice(5, 3), SkinFar, ShortsFar, ShoeFar, SoleFar);

        // Head coordinates: forward and up from the middle of the skull
        Vector2 Face(float forward, float up) => head.EndPoint + head.Axis * up - Up(head) * forward;
        var face = new Shape(ink);
        face.Limb(At(torso, 0.85f, 0f), Face(-0.02f, -0.05f), 0.060f, 0.046f, 0.045f, 0.047f);
        face.Blob([
            Face(-0.10f, 0f), Face(-0.08f, 0.07f), Face(-0.02f, 0.108f), Face(0.05f, 0.093f), Face(0.083f, 0.05f), Face(0.086f, 0.018f),
            Face(0.108f, -0.016f), Face(0.088f, -0.032f), Face(0.090f, -0.058f), Face(0.072f, -0.094f), Face(0.025f, -0.088f), Face(-0.02f, -0.062f), Face(-0.075f, -0.06f)]);
        face.Draw(Skin, HumanLine);
        var hair = new Shape(ink);
        hair.Blob([
            Face(-0.108f, 0.005f), Face(-0.09f, 0.08f), Face(-0.02f, 0.122f), Face(0.058f, 0.104f), Face(0.085f, 0.066f), Face(0.045f, 0.068f),
            Face(0.012f, 0.045f), Face(0.004f, 0.008f), Face(-0.03f, 0.012f), Face(-0.045f, -0.035f), Face(-0.075f, -0.07f)]);
        hair.Draw(Hair, null);
        ink.Ellipse(SkinFar, Face(-0.016f, -0.008f), 0.013f, 0.019f);
        ink.Ellipse(Dark, Face(0.063f, 0.012f), 0.008f, 0.010f);
        ink.Stroke(Hair, Face(0.050f, 0.034f), Face(0.077f, 0.034f), 0.008f);
        ink.Stroke(SkinFar, Face(0.062f, -0.058f), Face(0.084f, -0.055f), 0.006f);

        var trunk = new Shape(ink);
        trunk.Blob([
            At(torso, -1.12f, 0.03f), At(torso, -0.92f, 0.112f), At(torso, -0.5f, 0.080f), At(torso, 0f, 0.088f), At(torso, 0.55f, 0.112f),
            At(torso, 0.92f, 0.080f), At(torso, 1.06f, 0.02f), At(torso, 0.98f, -0.05f), At(torso, 0.72f, -0.108f), At(torso, 0.4f, -0.122f),
            At(torso, -0.15f, -0.092f), At(torso, -0.6f, -0.088f), At(torso, -1f, -0.090f)]);
        trunk.Draw(Shirt, ClothLine);
        using (trunk.Clip())
        {
            ink.Stroke(Stripe, At(torso, -0.55f, 0.01f), At(torso, 0.95f, 0.0f), 0.028f);
            ink.Stroke(Shorts, At(torso, -0.95f, 0.2f), At(torso, -0.95f, -0.2f), 0.21f);
        }

        HumanLeg(ink, b.Slice(2, 3), Skin, Shorts, Shoe, Sole);
        HumanArm(ink, b.Slice(8, 2), Skin);
    }

    private static void HumanLeg(in Ink ink, ReadOnlySpan<RagdollSegment> leg, IBrush skin, IBrush shorts, IBrush shoe, IBrush sole)
    {
        Vector2 hip = leg[0].StartPoint, knee = leg[1].StartPoint, ankle = leg[1].EndPoint;
        var foot = leg[2];
        var shape = new Shape(ink);
        shape.Limb(hip, knee, 0.085f, 0.052f, 0.082f, 0.070f);
        shape.Limb(knee, ankle, 0.050f, 0.033f, 0.040f, 0.062f); // the calf is at the back
        shape.Limb(ankle, At(foot, -0.55f, 0.02f), 0.033f, 0.035f);
        shape.Draw(skin, HumanLine);

        var cloth = new Shape(ink);
        cloth.Limb(hip, Vector2.Lerp(hip, knee, 0.55f), 0.094f, 0.083f, 0.092f, 0.088f);
        cloth.Draw(shorts, null);

        var upper = new Shape(ink);
        upper.Blob([
            At(foot, -1.27f, 0.005f), At(foot, -1.22f, 0.055f), At(foot, -0.85f, 0.080f), At(foot, -0.35f, 0.078f), At(foot, 0.25f, 0.046f),
            At(foot, 0.95f, 0.030f), At(foot, 1.28f, 0.002f), At(foot, 1.05f, -0.026f), At(foot, 0f, -0.024f), At(foot, -1.05f, -0.030f)]);
        upper.Draw(shoe, ClothLine);
        ink.Stroke(sole, At(foot, -1.1f, -0.025f), At(foot, 1.08f, -0.021f), 0.016f);
    }

    private static void HumanArm(in Ink ink, ReadOnlySpan<RagdollSegment> arm, IBrush skin)
    {
        Vector2 shoulder = arm[0].StartPoint, elbow = arm[1].StartPoint, hand = arm[1].EndPoint;
        var wrist = Vector2.Lerp(elbow, hand, 0.8f);
        var shape = new Shape(ink);
        shape.Limb(shoulder, elbow, 0.052f, 0.036f, 0.046f, 0.044f);
        shape.Limb(elbow, wrist, 0.036f, 0.023f, 0.034f, 0.036f);
        shape.Limb(wrist, hand, 0.026f, 0.034f);
        shape.Draw(skin, HumanLine);
    }

    private static void DrawOstrich(in Ink ink, ReadOnlySpan<RagdollSegment> b)
    {
        ref readonly var torso = ref b[0];
        ref readonly var head = ref b[3];
        ref readonly var tail = ref b[4];

        OstrichLeg(ink, b.Slice(9, 4), BirdSkinFar);

        var plumes = new Shape(ink);
        Vector2 root = At(torso, -0.75f, 0.06f);
        for (int i = 0; i < 4; i++)
        {
            Vector2 end = At(tail, 1.1f - 0.1f * i, 0.10f - 0.085f * i);
            plumes.Limb(root, end, 0.07f, 0.038f, 0.075f, 0.075f);
        }
        plumes.Draw(Plume, PlumeLine);

        var neck = new Shape(ink);
        neck.Ribbon([At(torso, 0.72f, 0.03f), b[1].StartPoint, b[2].StartPoint, b[2].EndPoint], [0.13f, 0.082f, 0.043f, 0.032f]);
        neck.Draw(BirdNeck, SkinLine);

        var bill = new Shape(ink);
        bill.Blob([In(head, 0.0f, 0.026f), In(head, 0.07f, 0.013f), In(head, 0.125f, -0.008f), In(head, 0.07f, -0.022f), In(head, 0f, -0.026f)]);
        bill.Draw(Beak, SkinLine);
        ink.Stroke(BirdSkinFar, In(head, 0.02f, -0.006f), In(head, 0.10f, -0.009f), 0.006f);
        var skull = new Shape(ink);
        skull.Blob([
            In(head, -0.115f, 0.0f), In(head, -0.09f, 0.040f), In(head, -0.04f, 0.052f), In(head, 0.015f, 0.032f), In(head, 0.03f, 0f),
            In(head, 0.01f, -0.030f), In(head, -0.05f, -0.040f), In(head, -0.10f, -0.032f)]);
        skull.Draw(BirdNeck, SkinLine);
        ink.Ellipse(Glint, In(head, -0.025f, 0.014f), 0.019f, 0.019f);
        ink.Ellipse(Dark, In(head, -0.022f, 0.014f), 0.014f, 0.014f);

        var skin = new Shape(ink);
        skin.Blob([
            At(torso, -1.30f, 0.04f), At(torso, -0.95f, 0.17f), At(torso, -0.35f, 0.25f), At(torso, 0.3f, 0.245f), At(torso, 0.85f, 0.17f),
            At(torso, 1.22f, 0.04f), At(torso, 1.05f, -0.12f), At(torso, 0.5f, -0.205f), At(torso, -0.2f, -0.215f), At(torso, -0.85f, -0.13f)]);
        skin.Draw(Plumage, OstrichLine);

        OstrichLeg(ink, b.Slice(5, 4), BirdSkin);

        // The folded wing covers the thigh
        for (int i = 0; i < 3; i++)
        {
            var feather = new Shape(ink);
            feather.Limb(At(torso, -0.55f + 0.12f * i, 0.00f - 0.055f * i), At(torso, -1.12f + 0.14f * i, -0.055f - 0.055f * i), 0.06f, 0.034f, 0.062f, 0.062f);
            feather.Draw(Plume, PlumeLine);
        }
        var wing = new Shape(ink);
        wing.Blob([
            At(torso, -0.95f, 0.01f), At(torso, -0.55f, 0.15f), At(torso, 0.1f, 0.20f), At(torso, 0.65f, 0.14f), At(torso, 0.82f, 0.01f),
            At(torso, 0.5f, -0.10f), At(torso, -0.1f, -0.145f), At(torso, -0.65f, -0.11f)]);
        wing.Draw(Wing, OstrichLine);
        for (int i = 0; i < 3; i++)
            ink.Stroke(Plumage, At(torso, -0.72f + 0.10f * i, 0.055f - 0.055f * i), At(torso, 0.35f - 0.05f * i, 0.09f - 0.06f * i), 0.011f);
    }

    private static void OstrichLeg(in Ink ink, ReadOnlySpan<RagdollSegment> leg, IBrush skin)
    {
        Vector2 hip = leg[0].StartPoint, knee = leg[1].StartPoint, ankle = leg[2].StartPoint, ball = leg[2].EndPoint;
        var toe = leg[3];
        var shape = new Shape(ink);
        shape.Limb(ball, At(toe, 0.35f, -0.004f), 0.028f, 0.017f); // the small outer toe
        shape.Limb(hip, knee, 0.14f, 0.100f, 0.13f, 0.13f);
        shape.Limb(knee, ankle, 0.100f, 0.035f, 0.068f, 0.085f);
        shape.Limb(ankle, ball, 0.036f, 0.028f, 0.026f, 0.026f);
        shape.Limb(ball, toe.EndPoint, 0.030f, 0.024f, 0.030f, 0.028f);
        shape.Draw(skin, SkinLine);
        ink.Stroke(Dark, At(toe, 0.95f, 0.006f), At(toe, 1.28f, -0.012f), 0.016f);
    }

    private static void DrawKangaroo(in Ink ink, ReadOnlySpan<RagdollSegment> b)
    {
        ref readonly var torso = ref b[0];
        ref readonly var neck = ref b[1];
        ref readonly var head = ref b[2];

        KangarooArm(ink, b[12], KangarooFar, KangarooPawFar);
        KangarooLeg(ink, b.Slice(8, 3), KangarooFar, KangarooPawFar);

        var ear = new Shape(ink);
        AddKangarooEar(ear, head, -0.075f, -0.135f, 1f);
        ear.Draw(KangarooFar, KangarooLine);

        var skin = new Shape(ink);
        skin.Ribbon([At(torso, -0.45f, 0.02f), b[3].StartPoint, b[4].StartPoint, b[4].EndPoint], [0.15f, 0.118f, 0.062f, 0.028f]);
        skin.Blob([
            At(torso, -1.18f, 0f), At(torso, -0.9f, 0.135f), At(torso, -0.35f, 0.165f), At(torso, 0.3f, 0.135f), At(torso, 0.8f, 0.095f),
            At(neck, 0.1f, 0.062f), At(neck, 0.9f, 0.052f), In(head, -0.05f, -0.045f), At(neck, 0.1f, -0.066f), At(torso, 1.12f, -0.085f),
            At(torso, 0.7f, -0.118f), At(torso, 0.15f, -0.150f), At(torso, -0.4f, -0.185f), At(torso, -0.9f, -0.155f)]);
        skin.Blob([
            In(head, -0.125f, 0f), In(head, -0.095f, 0.054f), In(head, -0.035f, 0.060f), In(head, 0.03f, 0.036f), In(head, 0.09f, 0.026f),
            In(head, 0.118f, -0.002f), In(head, 0.098f, -0.032f), In(head, 0.03f, -0.045f), In(head, -0.05f, -0.058f)]);
        skin.Draw(KangarooCoat, KangarooLine);
        using (skin.Clip())
        {
            var pale = new Shape(ink);
            pale.Ribbon([At(torso, -0.8f, -0.17f), At(torso, 0f, -0.165f), At(torso, 0.8f, -0.12f), At(neck, 0.2f, -0.075f), In(head, 0.0f, -0.066f), In(head, 0.09f, -0.045f)],
                [0.05f, 0.058f, 0.045f, 0.028f, 0.022f, 0.02f]);
            pale.Draw(KangarooBelly, null);
        }
        ear = new Shape(ink);
        AddKangarooEar(ear, head, -0.052f, -0.085f, 1f);
        ear.Draw(KangarooNear, KangarooLine);
        ear = new Shape(ink);
        AddKangarooEar(ear, head, -0.052f, -0.085f, 0.55f);
        ear.Draw(KangarooEar, null);

        ink.Ellipse(Dark, In(head, 0.110f, 0.008f), 0.015f, 0.013f);
        ink.Ellipse(Dark, In(head, -0.005f, 0.018f), 0.013f, 0.013f);
        ink.Ellipse(Glint, In(head, 0.000f, 0.023f), 0.0045f, 0.0045f);
        ink.Stroke(KangarooPaw, In(head, 0.065f, -0.020f), In(head, 0.105f, -0.018f), 0.006f);

        KangarooLeg(ink, b.Slice(5, 3), KangarooNear, KangarooPaw);
        KangarooArm(ink, b[11], KangarooNear, KangarooPaw);
    }

    private static void AddKangarooEar(Shape shape, in RagdollSegment head, float root, float tip, float width)
    {
        Vector2 a = In(head, root, 0.045f), c = In(head, tip, 0.185f), side = In(head, 0.030f * width, 0) - In(head, 0, 0);
        var middle = Vector2.Lerp(a, c, 0.5f);
        shape.Blob([a - side * 0.6f, middle - side, c, middle + side, a + side * 0.6f]);
    }

    private static void KangarooLeg(in Ink ink, ReadOnlySpan<RagdollSegment> leg, IBrush coat, IBrush paw)
    {
        Vector2 hip = leg[0].StartPoint, knee = leg[1].StartPoint, ankle = leg[1].EndPoint;
        var foot = leg[2];
        var toes = new Shape(ink);
        toes.Limb(At(foot, 0.35f, 0f), foot.EndPoint, 0.026f, 0.024f);
        toes.Limb(foot.EndPoint, At(foot, 1.22f, -0.008f), 0.022f, 0.010f);
        toes.Draw(paw, KangarooLine);
        var shape = new Shape(ink);
        shape.Limb(hip, knee, 0.145f, 0.066f, 0.115f, 0.120f);
        shape.Limb(knee, ankle, 0.064f, 0.030f, 0.040f, 0.056f);
        shape.Limb(ankle, foot.StartPoint, 0.030f, 0.032f);
        shape.Limb(foot.StartPoint, At(foot, 0.5f, 0f), 0.032f, 0.026f, 0.030f, 0.026f);
        shape.Draw(coat, KangarooLine);
    }

    private static void KangarooArm(in Ink ink, in RagdollSegment arm, IBrush coat, IBrush paw)
    {
        Vector2 elbow = At(arm, -0.05f, -0.035f), wrist = At(arm, 0.75f, 0.015f);
        var hand = new Shape(ink);
        hand.Limb(wrist, At(arm, 1.15f, 0.012f), 0.019f, 0.015f);
        hand.Draw(paw, KangarooLine);
        var shape = new Shape(ink);
        shape.Limb(arm.StartPoint, elbow, 0.046f, 0.030f, 0.042f, 0.042f);
        shape.Limb(elbow, wrist, 0.030f, 0.019f, 0.026f, 0.026f);
        shape.Draw(coat, KangarooLine);
    }

    /// <summary>Left of the axis of a bone: up for the trunk, forward for a hanging limb.</summary>
    private static Vector2 Up(in RagdollSegment s)
    {
        var axis = s.Axis;
        return new(-axis.Y, axis.X);
    }

    /// <summary>A point of the skin: <paramref name="along"/> is -1 at the start and 1 at the end of the bone, <paramref name="up"/> is in metres.</summary>
    private static Vector2 At(in RagdollSegment s, float along, float up) => s.Position + s.Axis * (along * s.HalfLength) + Up(s) * up;

    /// <summary>Metres along and above the bone, from its middle.</summary>
    private static Vector2 In(in RagdollSegment s, float x, float y) => s.Position + s.Axis * x + Up(s) * y;

    private readonly struct Ink(DrawingContext context, Func<Vector2, Point> toScreen, double scale)
    {
        public DrawingContext Context => context;
        public Point ToScreen(Vector2 p) => toScreen(p);
        public Size Radius(float r) => new(r * scale, r * scale);
        public void Ellipse(IBrush brush, Vector2 center, float rx, float ry) => context.DrawEllipse(brush, null, toScreen(center), rx * scale, ry * scale);
        public void Stroke(IBrush brush, Vector2 a, Vector2 b, float width) =>
            context.DrawLine(new Pen(brush, width * scale, lineCap: PenLineCap.Round), toScreen(a), toScreen(b));
    }

    /// <summary>Overlapping figures that are painted as one. All run clockwise, so that overlaps don't cancel out.</summary>
    private sealed class Shape
    {
        private readonly Ink _ink;
        private readonly StreamGeometry _geometry = new();
        private StreamGeometryContext? _path; // open until the shape is used

        public Shape(in Ink ink)
        {
            _ink = ink;
            _path = _geometry.Open();
            _path.SetFillRule(FillRule.NonZero);
        }

        /// <summary>
        /// A tapered piece with round ends. <paramref name="front"/> and <paramref name="back"/> are the radii halfway on
        /// the left and on the right of the direction from a to b, to shape muscles.
        /// </summary>
        public void Limb(Vector2 a, Vector2 b, float ra, float rb, float front = 0, float back = 0)
        {
            var along = b - a;
            float length = along.Length();
            if (length < 1e-4f || _path is not { } path) return;
            var n = new Vector2(-along.Y, along.X) / length;
            float straight = (ra + rb) * 0.5f;
            // The radius of the control points for which a Bezier curve passes through the wanted one
            float f = (8 * (front == 0 ? straight : front) - ra - rb) / 6, k = (8 * (back == 0 ? straight : back) - ra - rb) / 6;
            Vector2 p = a + along * 0.3f, q = a + along * 0.65f;
            path.BeginFigure(_ink.ToScreen(a + n * ra), true);
            path.CubicBezierTo(_ink.ToScreen(p + n * f), _ink.ToScreen(q + n * f), _ink.ToScreen(b + n * rb));
            path.ArcTo(_ink.ToScreen(b - n * rb), _ink.Radius(rb), 0, false, SweepDirection.Clockwise);
            path.CubicBezierTo(_ink.ToScreen(q - n * k), _ink.ToScreen(p - n * k), _ink.ToScreen(a - n * ra));
            path.ArcTo(_ink.ToScreen(a + n * ra), _ink.Radius(ra), 0, false, SweepDirection.Clockwise);
            path.EndFigure(true);
        }

        /// <summary>A closed smooth curve through the points, in either order.</summary>
        public void Blob(ReadOnlySpan<Vector2> points)
        {
            if (_path is not { } path) return;
            int n = points.Length;
            float area = 0;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = points[i], b = points[(i + 1) % n];
                area += a.X * b.Y - a.Y * b.X;
            }
            int step = area > 0 ? n - 1 : 1; // backwards when they run counterclockwise
            path.BeginFigure(_ink.ToScreen(points[0]), true);
            for (int i = 0, at = 0; i < n; i++, at = (at + step) % n)
            {
                Vector2 before = points[(at + n - step) % n], a = points[at], b = points[(at + step) % n], after = points[(at + 2 * step) % n];
                path.CubicBezierTo(_ink.ToScreen(a + (b - before) / 6), _ink.ToScreen(b - (after - a) / 6), _ink.ToScreen(b));
            }
            path.EndFigure(true);
        }

        /// <summary>A bendy tube with round ends along a smooth curve through the centers.</summary>
        public void Ribbon(ReadOnlySpan<Vector2> centers, ReadOnlySpan<float> radii)
        {
            if (_path is not { } path) return;
            const int pieces = 6;
            int last = centers.Length - 1, count = last * pieces + 1;
            Span<Vector2> left = stackalloc Vector2[count], right = stackalloc Vector2[count];
            float r = 0;
            for (int i = 0; i < count; i++)
            {
                int at = Math.Min(i / pieces, last - 1);
                float t = i / (float)pieces - at;
                Vector2 a = centers[at], b = centers[at + 1];
                Vector2 va = at > 0 ? (b - centers[at - 1]) * 0.5f : b - a, vb = at + 2 <= last ? (centers[at + 2] - a) * 0.5f : b - a;
                float t2 = t * t, t3 = t2 * t;
                var center = a * (2 * t3 - 3 * t2 + 1) + va * (t3 - 2 * t2 + t) + b * (3 * t2 - 2 * t3) + vb * (t3 - t2);
                var along = a * (6 * t2 - 6 * t) + va * (3 * t2 - 4 * t + 1) + b * (6 * t - 6 * t2) + vb * (3 * t2 - 2 * t);
                r = radii[at] + (radii[at + 1] - radii[at]) * t;
                var n = new Vector2(-along.Y, along.X) * (r / MathF.Max(1e-5f, along.Length()));
                (left[i], right[i]) = (center + n, center - n);
            }
            path.BeginFigure(_ink.ToScreen(left[0]), true);
            for (int i = 1; i < count; i++) path.LineTo(_ink.ToScreen(left[i]));
            path.ArcTo(_ink.ToScreen(right[count - 1]), _ink.Radius(r), 0, false, SweepDirection.Clockwise);
            for (int i = count - 2; i >= 0; i--) path.LineTo(_ink.ToScreen(right[i]));
            path.ArcTo(_ink.ToScreen(left[0]), _ink.Radius(radii[0]), 0, false, SweepDirection.Clockwise);
            path.EndFigure(true);
        }

        private StreamGeometry Finish()
        {
            _path?.Dispose();
            _path = null;
            return _geometry;
        }

        public void Draw(IBrush fill, IPen? outline)
        {
            var geometry = Finish();
            if (outline != null) _ink.Context.DrawGeometry(null, outline, geometry);
            _ink.Context.DrawGeometry(fill, null, geometry);
        }

        public DrawingContext.PushedState Clip() => _ink.Context.PushGeometryClip(Finish());
    }
}
