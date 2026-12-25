using System.Numerics;
using SimFeed.Engine.Scene;

namespace SimFeed.Engine.Rendering;

/// <summary>
/// The drones, the boat, the birds and the people. They are drawn in metres and then scaled to one metre each way, like
/// the other models. Body() takes the entity's colour.
/// </summary>
static partial class EntityModels
{
    static readonly Vector3 MultiRotorSize = new(1.2f, 1.2f, 0.4f), FixedWingSize = new(1.8f, 2.9f, 0.6f), BoatSize = new(7.0f, 2.5f, 2.2f),
        BigBirdSize = new(0.9f, 2.2f, 0.35f), SmallBirdSize = new(0.22f, 0.36f, 0.09f), PersonSize = new(0.65f, 0.6f, 1.8f), GroupSize = new(3.0f, 3.0f, 1.8f);

    // ---- drones

    /// <summary>A quadcopter with a camera underneath, on two skids.</summary>
    static void MultiRotor(MeshData m)
    {
        Ellipsoid(m, new(0, 0, .22f), new(.20f, .14f, .075f), Body());
        Accent(m, () => Warm(m, Heat.Running, () => Box(m, new(-.02f, 0, .305f), new(.20f, .11f, .055f), Dark)));   // battery
        var arm = 0;
        foreach (var (x, y) in new[] { (1, 1), (1, -1), (-1, -1), (-1, 1) })
        {
            var at = new Vector3(x * .34f, y * .34f, .25f);
            Limb(m, Dark, (new(x * .10f, y * .07f, .22f), .032f), (at, .024f));
            var turn = .5f + arm++ * 1.3f;
            Accent(m, () =>
            {
                Warm(m, Heat.Engine, () => Cylinder(m, at + new Vector3(0, 0, .035f), .048f, .08f, x > 0 ? Body() : Metal));
                Box(m, at + new Vector3(0, 0, .095f), new(.50f, .042f, .008f), Dark, yaw: turn);       // propeller
                Cylinder(m, at + new Vector3(0, 0, .11f), .018f, .03f, Metal);
            });
        }
        foreach (var side in new[] { 1f, -1f })
        {
            Limb(m, Dark, (new(-.17f, side * .17f, .014f), .014f), (new(.17f, side * .17f, .014f), .014f));
            foreach (var x in new[] { -.09f, .09f }) Limb(m, Dark, (new(x, side * .17f, .014f), .012f), (new(x, side * .08f, .18f), .012f));
        }
        Box(m, new(.11f, 0, .135f), new(.06f, .07f, .04f), Dark);                                       // camera
        Ellipsoid(m, new(.13f, 0, .095f), new(.045f), Glass);
        Fit(m, MultiRotorSize);
    }

    /// <summary>A small survey or military drone: a straight wing, two tail booms and a pushing propeller.</summary>
    static void FixedWing(MeshData m)
    {
        Loft(m, [Oval(.90f, 0, .26f, .005f, .005f), Oval(.84f, 0, .26f, .06f, .06f), Oval(.66f, 0, .27f, .11f, .12f), Oval(.25f, 0, .27f, .12f, .13f),
            Oval(-.15f, 0, .28f, .10f, .11f), Oval(-.36f, 0, .29f, .06f, .07f), Oval(-.37f, 0, .29f, .005f, .005f)], (_, _) => Body());
        foreach (var side in new[] { 1f, -1f })
        {
            Wing(m, Body(), side, (.22f, 0, .39f, .34f, .045f), (.19f, .60f, .40f, .30f, .035f), (.10f, 1.38f, .45f, .18f, .02f));
            Accent(m, () => Wing(m, Dark, side, (.10f, 1.38f, .45f, .18f, .02f), (.04f, 1.45f, .56f, .09f, .01f)));  // winglet
            Limb(m, Dark, (new(.10f, side * .38f, .38f), .022f), (new(-.85f, side * .38f, .34f), .018f));
            Accent(m, () => Loft(m, [Upright(-.68f, side * .38f, .32f, .19f, .016f), Upright(-.78f, side * .38f, .57f, .11f, .01f)], (_, _) => Body(210)));
            Box(m, new(.02f, side * .09f, .17f), new(.05f, .02f, .06f), Dark);
        }
        Accent(m, () => Box(m, new(-.79f, 0, .47f), new(.13f, .78f, .012f), Body(225)));                // tail plane
        Warm(m, Heat.Engine, () => Limb(m, Metal, (new(-.34f, 0, .29f), .055f), (new(-.45f, 0, .29f), .045f)));
        Accent(m, () => Box(m, new(-.475f, 0, .29f), new(.012f, .045f, .50f), Dark));                   // propeller
        Box(m, new(.56f, 0, .16f), new(.08f, .06f, .05f), Dark);
        Ellipsoid(m, new(.58f, 0, .10f), new(.065f), Glass);                                             // camera
        foreach (var side in new[] { 1f, -1f }) Limb(m, Dark, (new(.10f, side * .08f, .19f), .012f), (new(.04f, side * .26f, .012f), .012f));
        Limb(m, Dark, (new(.58f, 0, .09f), .012f), (new(.74f, 0, .012f), .012f));
        Fit(m, FixedWingSize);
    }

    // ---- boat

    /// <summary>An open motor boat with a console, a helmsman and an outboard motor.</summary>
    static void Boat(MeshData m)
    {
        // Along the boat: how far forward, half the width at the top, the height of the keel and of the top edge.
        (float X, float W, float Keel, float Top)[] stations =
        [
            (3.5f, .02f, .78f, .92f), (3.0f, .48f, .36f, .90f), (2.1f, .93f, .10f, .86f), (.8f, 1.20f, 0, .80f), (-1.2f, 1.25f, 0, .76f), (-3.0f, 1.14f, .03f, .76f),
        ];
        Vector3[] Cut((float X, float W, float Keel, float Top) s)
        {
            var chine = s.Keel + (s.Top - s.Keel) * .42f;
            return
            [
                new(s.X, 0, s.Keel), new(s.X, s.W * .82f, chine), new(s.X, s.W, s.Top), new(s.X, s.W * .86f, s.Top + .04f),
                new(s.X, s.W * .80f, s.Top - .16f), new(s.X, -s.W * .80f, s.Top - .16f), new(s.X, -s.W * .86f, s.Top + .04f), new(s.X, -s.W, s.Top), new(s.X, -s.W * .82f, chine),
            ];
        }
        var white = Fixed(222, 224, 222);
        var rings = stations.Select(Cut).ToArray();
        // The bottom is dark, the sides take the entity's colour, and the deck is white.
        Loft(m, rings, (_, side) => side is 0 or 8 ? Dark : side is 1 or 7 ? Body() : white, smooth: false);
        var deck = m.Vertices.Count;
        for (var i = 0; i < deck; i++)                                                                   // the white parts
            if (m.Vertices[i].Color == white) m.Vertices[i] = m.Vertices[i] with { Uv = new(AccentMark, 0) };
        Face(m, Body(235), -Vector3.UnitX, rings[^1]);
        Accent(m, () =>                                                                                  // decks, console, bench and crew
        {
            Box(m, new(2.25f, 0, .80f), new(.9f, 1.30f, .10f), white);                                       // fore deck
            Box(m, new(.35f, 0, 1.00f), new(.65f, .85f, .80f), white);                                       // console
            Box(m, new(.62f, 0, 1.52f), new(.05f, .85f, .30f), Glass);
            Box(m, new(-1.55f, 0, .83f), new(.45f, 1.5f, .45f), Body(215));                                  // bench
            Warm(m, Heat.Body, () => Human(m, new(-.45f, 0, .60f), 0, .92f, Fixed(206, 98, 34), Fixed(44, 50, 66), 0));
        });
        foreach (var side in new[] { 1f, -1f })
        {
            Limb(m, Metal, (new(3.25f, side * .28f, 1.22f), .022f), (new(1.6f, side * .98f, 1.16f), .022f));
            foreach (var at in new[] { new Vector3(3.25f, side * .28f, .90f), new(2.4f, side * .66f, .84f), new(1.6f, side * .98f, .80f) })
                Limb(m, Metal, (at, .018f), (at with { Z = at.X > 3 ? 1.22f : at.X > 2 ? 1.19f : 1.16f }, .018f));
        }
        Box(m, new(-3.12f, 0, .55f), new(.18f, .20f, .75f), Dark);                                       // outboard motor
        Warm(m, Heat.Engine, () => Box(m, new(-3.24f, 0, 1.08f), new(.48f, .40f, .40f), Dark));
        Cylinder(m, new(.1f, 0, 1.75f), .025f, .9f, Metal);                                              // mast
        Ellipsoid(m, new(.1f, 0, 2.17f), new(.05f, .05f, .03f), Lamp);
        Fit(m, BoatSize);
    }

    // ---- birds

    /// <summary>A soaring bird of prey, such as an eagle or a kite, with spread flight feathers.</summary>
    static void BigBird(MeshData m)
    {
        var beak = Fixed(206, 160, 60);
        Warm(m, Heat.Body, () =>
        {
            Loft(m, [Oval(.27f, 0, .16f, .03f, .03f), Oval(.18f, 0, .15f, .085f, .085f), Oval(.02f, 0, .14f, .10f, .095f), Oval(-.16f, 0, .14f, .065f, .06f), Oval(-.26f, 0, .14f, .03f, .02f)], (_, _) => Body(230));
            Accent(m, () => Ellipsoid(m, new(.31f, 0, .175f), new(.065f, .052f, .052f), Fixed(214, 206, 188)));   // head
            Limb(m, beak, (new(.36f, 0, .175f), .024f), (new(.45f, 0, .148f), .003f));
            Accent(m, () => Feather(m, Body(180), new(-.22f, .045f, .145f), new(-.45f, .15f, .15f), new(-.45f, -.15f, .15f), new(-.22f, -.045f, .145f)));
            foreach (var side in new[] { 1f, -1f })
            {
                Vector3 P(float x, float y, float z) => new(x, side * y, z);
                Wing(m, Body(), side, (.16f, .05f, .160f, .24f, .040f), (.19f, .22f, .196f, .27f, .030f), (.20f, .40f, .220f, .29f, .022f));
                Wing(m, Body(195), side, (.20f, .40f, .220f, .29f, .022f), (.17f, .57f, .236f, .29f, .016f), (.11f, .74f, .250f, .25f, .010f), (.085f, .80f, .254f, .21f, .006f));
                for (var i = 0; i < 5; i++)                                                              // the spread tip
                {
                    float from = .085f - i * .055f, to = .12f - i * .10f, lift = .34f - i * .012f;
                    Accent(m, () => Feather(m, Body(130), P(from, .75f, .252f), P(to, 1.10f - Math.Abs(i - 1.5f) * .035f, lift), P(to - .035f, 1.08f - Math.Abs(i - 1.5f) * .035f, lift), P(from - .048f, .75f, .25f)));
                }
                Limb(m, beak, (new(-.06f, side * .04f, .07f), .012f), (new(-.16f, side * .045f, .01f), .008f));
            }
        });
        Fit(m, BigBirdSize);
    }

    /// <summary>A sparrow or a swallow with open wings.</summary>
    static void SmallBird(MeshData m)
    {
        Warm(m, Heat.Body, () =>
        {
            Ellipsoid(m, new(0, 0, .042f), new(.065f, .033f, .032f), Body(235));
            Accent(m, () => Ellipsoid(m, new(.062f, 0, .056f), new(.028f, .025f, .025f), Body(180)));
            Limb(m, Fixed(60, 52, 44), (new(.085f, 0, .055f), .009f), (new(.11f, 0, .05f), .001f));
            Accent(m, () => Feather(m, Body(150), new(-.05f, .014f, .045f), new(-.11f, .04f, .048f), new(-.11f, -.04f, .048f), new(-.05f, -.014f, .045f)));
            foreach (var side in new[] { 1f, -1f })
            {
                Wing(m, Body(), side, (.030f, .015f, .050f, .075f, .012f), (.042f, .055f, .064f, .085f, .008f), (.032f, .095f, .075f, .072f, .005f));
                Accent(m, () => Wing(m, Body(160), side, (.032f, .095f, .075f, .072f, .005f), (.004f, .135f, .082f, .050f, .003f), (-.040f, .180f, .086f, .010f, .001f)));
                Limb(m, Fixed(60, 52, 44), (new(0, side * .012f, .018f), .004f), (new(-.012f, side * .014f, .002f), .003f));
            }
        });
        Fit(m, SmallBirdSize);
    }

    // ---- people

    static void Person(MeshData m)
    {
        Human(m, new(-.05f, 0, 0), 0, 1, Body(), Fixed(48, 52, 66), .16f);
        Fit(m, PersonSize);
    }

    /// <summary>Five people who stand and walk together, one of them a child. Two wear the entity's colour.</summary>
    static void PersonGroup(MeshData m)
    {
        uint trousers = Fixed(48, 52, 66), jeans = Fixed(62, 84, 112);
        Human(m, new(.95f, .15f, 0), -.2f, 1, Body(), trousers, .2f);
        Human(m, new(.15f, -.95f, 0), .5f, .96f, Fixed(70, 98, 74), jeans, .08f);
        Human(m, new(-.10f, .75f, 0), -.7f, .92f, Fixed(198, 188, 164), trousers, .14f);
        Human(m, new(-.95f, -.20f, 0), .1f, 1.02f, Body(190), jeans, .22f);
        Human(m, new(.25f, .05f, 0), -.1f, .66f, Fixed(212, 170, 60), jeans, .1f);
        Fit(m, GroupSize);
    }

    /// <summary>One person, about 1.75 m at scale 1, facing along the yaw. Stride moves one foot ahead of the other.</summary>
    static void Human(MeshData m, Vector3 at, float yaw, float scale, uint shirt, uint trousers, float stride)
    {
        var turn = Matrix4x4.CreateRotationZ(yaw);
        Vector3 P(float x, float y, float z) => at + Vector3.Transform(new Vector3(x, y, z) * scale, turn);
        void Part(uint color, params (Vector3 At, float Radius)[] line) => Limb(m, color, [.. line.Select(p => (p.At, p.Radius * scale))]);
        var hair = Fixed(58, 44, 34);
        Warm(m, Heat.Body, () =>
        {
            foreach (var side in new[] { 1f, -1f })
            {
                var step = side * stride;
                Accent(m, () =>
                {
                    Part(trousers, (P(0, side * .09f, .92f), .085f), (P(step * .6f, side * .10f, .50f), .065f), (P(step, side * .11f, .10f), .048f));
                    Part(Dark, (P(step - .05f, side * .11f, .045f), .052f), (P(step + .15f, side * .12f, .038f), .042f));
                });
                // Arms swing against the legs.
                var hand = P(-step * .6f, side * .27f, .85f);
                Part(shirt, (P(0, side * .20f, 1.43f), .062f), (P(-step * .25f, side * .255f, 1.14f), .046f), (hand, .034f));
                Warm(m, Heat.Skin, () => Ellipsoid(m, hand - new Vector3(0, 0, .055f * scale), new Vector3(.032f, .03f, .06f) * scale, Skin));
            }
            var torso = m.Vertices.Count;
            Loft(m,
            [
                .. new (float Z, float W, float D)[] { (.86f, .10f, .08f), (.96f, .165f, .11f), (1.12f, .14f, .095f), (1.34f, .185f, .12f), (1.46f, .19f, .10f), (1.52f, .07f, .05f) }
                    .Select(s => Ring(14, a => P(MathF.Sin(a) * s.D, MathF.Cos(a) * s.W, s.Z))),
            ], (row, _) => row == 0 ? trousers : shirt);
            for (var i = torso; i < m.Vertices.Count; i++)                                               // the hips are trousers
                if (m.Vertices[i].Color == trousers) m.Vertices[i] = m.Vertices[i] with { Uv = new(AccentMark, 0) };
            Warm(m, Heat.Skin, () =>
            {
                Part(Skin, (P(0, 0, 1.50f), .05f), (P(0, 0, 1.58f), .048f));
                Ellipsoid(m, P(.01f, 0, 1.645f), new Vector3(.095f, .088f, .11f) * scale, Skin);
            });
            Accent(m, () => Ellipsoid(m, P(-.012f, 0, 1.685f), new Vector3(.105f, .097f, .085f) * scale, hair));
        });
    }

    // ---- parts

    /// <summary>A round rod through some points, with its own thickness at each of them.</summary>
    static void Limb(MeshData m, uint color, params (Vector3 At, float Radius)[] line)
    {
        var axis = Vector3.Normalize(line[^1].At - line[0].At);
        var a = Vector3.Normalize(Vector3.Cross(axis, MathF.Abs(axis.Z) > .9f ? Vector3.UnitY : Vector3.UnitZ));
        var b = Vector3.Cross(axis, a);
        Vector3[] Hoop(Vector3 at, float r) => Ring(12, t => at + (a * MathF.Cos(t) + b * MathF.Sin(t)) * r);
        // A ring of no size at each end closes the rod.
        Loft(m, [Hoop(line[0].At, .0001f), .. line.Select(p => Hoop(p.At, p.Radius)), Hoop(line[^1].At, .0001f)], (_, _) => color);
    }

    /// <summary>A ring around the long axis of a body.</summary>
    static Vector3[] Oval(float x, float y, float z, float halfWidth, float halfHeight) =>
        Ring(16, a => new(x, y + MathF.Sin(a) * halfWidth, z + MathF.Cos(a) * halfHeight));

    /// <summary>A wing to one side, through sections: leading edge, distance out, height, chord and thickness.</summary>
    static void Wing(MeshData m, uint color, float side, params (float Front, float Out, float Z, float Chord, float Thickness)[] sections) =>
        Loft(m, [.. sections.Select(s => Ring(14, a =>
        {
            var along = (1 - MathF.Cos(a)) / 2;
            return new(s.Front - along * s.Chord, side * s.Out, s.Z + MathF.Sin(a) * s.Thickness * .5f);
        }))], (_, _) => color);

    /// <summary>A section of an upright fin.</summary>
    static Vector3[] Upright(float front, float y, float z, float chord, float thickness) => Ring(14, a =>
        new(front - (1 - MathF.Cos(a)) / 2 * chord, y + MathF.Sin(a) * thickness * .5f, z));

    /// <summary>A flat feather or fan between four corners, seen from both sides.</summary>
    static void Feather(MeshData m, uint color, Vector3 a, Vector3 b, Vector3 c, Vector3 d) => Face(m, color, Vector3.UnitZ, a, b, c, d);

    /// <summary>From metres to a model that is one metre long, wide and high. The shader stretches it again.</summary>
    static void Fit(MeshData m, Vector3 size)
    {
        for (var i = 0; i < m.Vertices.Count; i++)
        {
            var v = m.Vertices[i];
            m.Vertices[i] = v with { Position = v.Position / size, Normal = Vector3.Normalize(v.Normal * size) };
        }
    }
}
