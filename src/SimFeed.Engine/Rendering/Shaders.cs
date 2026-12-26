namespace SimFeed.Engine.Rendering;

static class Shaders
{
    /// <summary>
    /// The sky and one flat layer of clouds, cut out of 3D noise where the layer is. The camera is at the origin. The
    /// numbers 96000 and uCloudOrigin are explained in Streaming/Sky.cs.
    /// </summary>
    const string Sky = """

        uniform sampler3D uCloudNoise;
        uniform vec3 uCloudOrigin, uCloudEast, uCloudNorth, uCloudUp, uSun;
        uniform float uCloudCover, uCloudHeight, uSunlight, uSight;

        // The cloud above or below a point: x is how much it covers and y is how thick it is, both 0 to 1.
        vec2 cloudAt(vec3 p) {
            vec3 q = (uCloudOrigin + uCloudEast * p.x + uCloudNorth * p.y + uCloudUp * p.z) / 96000.0;
            #ifdef SIMPLE
            float d = textureLod(uCloudNoise, q * 8.0, 0.0).r + (textureLod(uCloudNoise, q.zxy * 48.0 + 0.71, 0.0).r - 0.5) * 0.60;
            #else
            float d = texture(uCloudNoise, q * 8.0).r
                    + (texture(uCloudNoise, q.yzx + 0.37).r - 0.5) * 0.35
                    + (texture(uCloudNoise, q.zxy * 32.0 + 0.71).r - 0.5) * 0.50
                    + (texture(uCloudNoise, q * 128.0 + 0.19).r - 0.5) * 0.24;
            #endif
            float edge = mix(1.55, -0.55, uCloudCover);
            return vec2(smoothstep(edge - 0.04, edge + 0.20, d), clamp((d - edge) * 1.1, 0.0, 1.0));
        }

        // How much of the sun a cloud takes away.
        float cloudShade(vec3 p) {
            #ifdef SIMPLE
            vec3 q = (uCloudOrigin + uCloudEast * p.x + uCloudNorth * p.y + uCloudUp * p.z) / 96000.0;
            float edge = mix(1.55, -0.55, uCloudCover);
            return smoothstep(edge - 0.04, edge + 0.20, textureLod(uCloudNoise, q * 8.0, 0.0).r);
            #else
            return cloudAt(p).x;
            #endif
        }

        // Clouds are lit from above, so from below their thick parts are dark.
        vec3 cloudColor(float thick) {
            float lit = 0.68 + 0.32 * min(uSunlight, 1.3) * smoothstep(0.0, 0.35, uSun.z + 0.05);
            if (uCloudHeight < 0.0) return mix(vec3(0.83, 0.86, 0.90), vec3(0.98, 0.98, 0.97), thick) * lit;
            vec3 under = mix(vec3(0.97, 0.97, 0.97), mix(vec3(0.75, 0.78, 0.83), vec3(0.62, 0.65, 0.70), uCloudCover), thick);
            return under * lit;
        }

        // How far along a ray the clouds are, or -1 when it never gets there.
        float cloudDistance(vec3 from, vec3 d) {
            if (uCloudCover <= 0.0 || abs(d.z) < 0.001) return -1.0;
            float t = (uCloudHeight - from.z) / d.z;
            return t > 0.0 ? t : -1.0;
        }

        vec3 clearSky(vec3 d) {
            vec3 low = vec3(0.74, 0.80, 0.86), high = vec3(0.36, 0.53, 0.75);
            // A sky with many clouds is grey in the gaps and at the horizon.
            float grey = uCloudCover * uCloudCover * step(0.0, uCloudHeight);
            low = mix(low, vec3(0.70, 0.72, 0.75), grey);
            high = mix(high, vec3(0.55, 0.60, 0.68), grey);
            return mix(low, high, pow(clamp(d.z, 0.0, 1.0), 0.6));
        }

        vec3 throughClouds(vec3 behind, vec3 point, float t) {
            vec2 cloud = cloudAt(point);
            return mix(behind, cloudColor(cloud.y), cloud.x * 0.96 * exp(-1.5 * pow(t / (uSight * 1.5), 2.0)));
        }

        vec3 skyFrom(vec3 from, vec3 d) {
            vec3 color = clearSky(d);
            float t = cloudDistance(from, d);
            return t < 0.0 ? color : throughClouds(color, from + d * t, t);
        }

        // The sky in haze and in what mirrors it. The simple picture has no clouds there.
        vec3 skyBehind(vec3 from, vec3 d) {
            #ifdef SIMPLE
            return clearSky(d);
            #else
            return skyFrom(from, d);
            #endif
        }
        """;

    /// <summary>Smooth random values from 0 to 1. They repeat after the given number of cells, so that tiles fit together.</summary>
    const string Noise = """

        float random(vec2 c) {
            vec3 q = fract(vec3(c.xyx) * 0.1031);
            q += dot(q, q.yzx + 33.33);
            return fract((q.x + q.y) * q.z);
        }
        float noise(vec2 p, float cells) {
            vec2 i = floor(p), f = p - i;
            f = f * f * (3.0 - 2.0 * f);
            vec2 a = mod(i, cells), b = mod(i + 1.0, cells);
            return mix(mix(random(a), random(vec2(b.x, a.y)), f.x), mix(random(vec2(a.x, b.y)), random(b), f.x), f.y);
        }
        """;

    /// <summary>
    /// What a thermal camera sees. Temperatures go from 0, cold, to 1, hot. uSensor: 0 visible, 1 white hot, 2 black hot.
    /// </summary>
    const string Thermal = """

        uniform int uSensor;
        // A cloud is about as warm as the air around it, and much warmer than the clear sky behind it.
        const float CloudHeat = 0.30;
        // A clear sky is very cold overhead, and as warm as the air near the horizon.
        float skyHeat(vec3 d) { return mix(0.34, 0.06, pow(clamp(d.z, 0.0, 1.0), 0.45)); }
        vec4 heatColor(float t) {
            // More contrast around the warmth of the surroundings, as the gain control of a real camera gives.
            t = clamp((t - 0.45) * 1.45 + 0.43, 0.0, 1.0);
            return vec4(vec3(uSensor == 2 ? 1.0 - t : t), 1.0);
        }
        """;

    /// <summary>Tiles use uModel. Entities and trees also bring a matrix and colour for each instance.</summary>
    public const string SceneVertex = """
        #version 450 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        layout(location = 3) in vec4 aColor;
        layout(location = 4) in mat4 aInstance;
        layout(location = 8) in vec4 aTint;
        uniform mat4 uModel, uViewProjection;
        uniform bool uInstanced, uFromCamera;
        uniform int uKind;
        uniform vec4 uPart = vec4(-1e6, -1e6, 1e6, 1e6);
        out vec3 vPosition, vNormal;
        out vec2 vUv;
        out vec4 vColor;
        void main() {
            // A painted entity brings its second colour in the last column of its matrix.
            mat4 instance = aInstance;
            vec3 second = vec3(instance[0][3], instance[1][3], instance[2][3]);
            instance[0][3] = instance[1][3] = instance[2][3] = 0.0;
            mat4 model = uInstanced ? uModel * instance : uModel;
            vec4 p = model * vec4(aPosition, 1.0);
            vPosition = p.xyz;
            // Entities are stretched to size, so the normal needs the inverse stretch.
            mat3 m = mat3(model);
            vec3 s = vec3(dot(m[0], m[0]), dot(m[1], m[1]), dot(m[2], m[2]));
            vNormal = m * (aNormal / s);
            bool solid = uInstanced && aTint.a > 1.5;
            // An entity's aUv.x is how much it mirrors, plus 2 on accents. The mark has to go before corners are blended.
            float mirror = uKind == 1 ? fract(aUv.x) : aUv.x;
            vUv = vec2(solid ? min(mirror, 0.3) : mirror, aUv.y);   // a painted window mirrors no more than paint
            // Instances: colour alpha 1 takes the entity's colour, 0 keeps the model's own. An entity painted solid, with
            // tint alpha 2, takes its colour everywhere, and the second colour on its accents, where aUv.x is 2 or more.
            vColor = uInstanced ? vec4(solid ? (aUv.x >= 2.0 ? second : aTint.rgb) : aColor.rgb * mix(vec3(1.0), aTint.rgb, aColor.a), 1.0) : aColor;
            gl_Position = uViewProjection * p;
            // The inner sides of walls are never seen. Where buildings touch, one can stand in the same place as the outer
            // side of the next building, and would show through it. Shadows need both sides.
            bool wall = uFromCamera && uKind == 0 && aColor.a > 0.0 && abs(aNormal.z) < 0.01;
            #ifdef SIMPLE
            // The same, but quicker on a processor: all corners of such a wall fall together.
            if (wall && dot(vNormal, vPosition) > 0.0) gl_Position = vec4(0.0);
            #else
            gl_CullDistance[0] = wall ? -dot(vNormal, vPosition) : 1.0;
            #endif
            // While a part of a tile's ground is drawn: its west, north, east and south edge. At all other times uPart is
            // so large that nothing is cut off, because Mesa's software renderer looks at these also when they are off.
            gl_ClipDistance[0] = aUv.x - uPart.x;
            gl_ClipDistance[1] = aUv.y - uPart.y;
            gl_ClipDistance[2] = uPart.z - aUv.x;
            gl_ClipDistance[3] = uPart.w - aUv.y;
        }
        """;

    /// <summary>
    /// uLighting: 0 flat, 1 sun, 2 and up sun with shadows. uKind: 0 tiles, 1 entities, 2 trees. The camera is at the origin.
    /// </summary>
    public const string SceneFragment = "#version 450 core\n" + Sky + Noise + Thermal + """

        in vec3 vPosition, vNormal;
        in vec2 vUv;
        in vec4 vColor;
        out vec4 oColor;
        uniform sampler2D uGround;
        uniform sampler2DArrayShadow uShadow;
        uniform mat4 uShadowMatrix[3];
        uniform float uShadowTexel[3];
        uniform int uLighting, uKind, uGrain;
        uniform float uShadows, uTileSize, uCameraHeight;

        // How much of the sun reaches this point past buildings and entities, by the shadow maps.
        float unshaded(vec3 n) {
            if (uLighting < 2 || uShadows <= 0.0 || uSunlight <= 0.0) return 1.0;
            for (int i = 0; i < 3; i++) {
                vec3 q = (uShadowMatrix[i] * vec4(vPosition + n * uShadowTexel[i] * 1.5, 1.0)).xyz;
                vec2 edge = abs(q.xy - 0.5);
                float outside = max(edge.x, edge.y);
                if (outside > 0.49 || q.z <= 0.0 || q.z >= 1.0) continue;
                float e = 1.0 / float(textureSize(uShadow, 0).x), s = 0.0;
                for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++) s += texture(uShadow, vec4(q.xy + vec2(x, y) * e, i, q.z));
                s /= 9.0;
                return i == 2 ? mix(s, 1.0, smoothstep(0.40, 0.49, outside)) : s;
            }
            return 1.0;
        }

        // The windows of each style, in the order of WindowStyle: left, bottom, right and top, as parts of the space from one
        // window to the next.
        const vec4 Panes[10] = vec4[10](
            vec4(0.31, 0.28, 0.69, 0.74), vec4(0.36, 0.32, 0.64, 0.72), vec4(0.32, 0.28, 0.68, 0.74), vec4(0.02, 0.34, 0.98, 0.80),
            vec4(0.26, 0.00, 0.74, 1.00), vec4(0.06, 0.08, 0.94, 0.80), vec4(0.05, 0.74, 0.95, 0.86), vec4(0.38, 0.22, 0.62, 0.78),
            vec4(0.05, 0.60, 0.95, 0.80), vec4(0.04, 0.40, 0.96, 0.88));
        const int House = 1, Balconies = 2, Store = 5, Church = 7, Stadium = 8, Parking = 9;

        // How much there is of a pane that repeats at every whole number, from 0 up to x.
        vec2 panesUpTo(vec2 x, vec2 low, vec2 wide) { return floor(x) * wide + clamp(fract(x) - low, vec2(0.0), wide); }

        // How much of a pixel on a wall is window: one per whole number across, one row per whole number up from the ground.
        // Windows smaller than a few pixels would make moving patterns, so each direction turns into its average.
        // seen says how far single windows can still be told apart. open is 1 where there is no glass.
        float windowAt(out float seen, out float open) {
            int code = int(vColor.a * 255.0 + 0.5) - 96, style = code & 15;
            open = style >= Stadium ? 1.0 : 0.0;
            vec4 pane = Panes[style];
            vec2 cell = floor(vUv), size = max(fwidth(vUv), 1e-4);
            vec2 blur = smoothstep(vec2(0.25), vec2(0.5), size);
            seen = 1.0 - max(blur.x, blur.y);
            // Only the ground floor of a shop has glass, and nothing with a single row has a second one below the ground.
            float share = style == Store ? 1.0 - min(abs(cell.y), 1.0) : style > Store ? step(0.0, vUv.y) : 1.0;
            if (seen > 0.0) {
                if (style == House) share *= mix(0.65, step(0.35, random(mod(cell, 97.0) + 0.5)), seen);
                if (style == Balconies && mod(cell.x, 3.0) == 1.0) {
                    pane = mix(pane, vec4(0.14, 0.32, 0.86, 0.88), seen);
                    open = 0.6 * seen;
                }
                if (code >= 16 && cell.y == 0.0) pane = mix(pane, Panes[Store], seen);
                if (style == Church) {
                    float side = clamp((fract(vUv.x) - 0.5) * 2.0 / (pane.z - pane.x), -1.0, 1.0);
                    pane.w -= 0.12 * (1.0 - sqrt(1.0 - side * side));
                }
            }
            // Edges are softened over one and a half pixels, because over one they visibly jump from pixel to pixel when
            // the camera moves.
            vec2 soft = size * 1.5, wide = pane.zw - pane.xy;
            vec2 cover = (panesUpTo(vUv + soft * 0.5, pane.xy, wide) - panesUpTo(vUv - soft * 0.5, pane.xy, wide)) / soft;
            cover = mix(cover, wide, blur);
            return cover.x * cover.y * share;
        }

        // How much of a pixel on a bridge is the dashed line in the middle of the road, 4 m in every 10 m. aUv has metres.
        float lineAt() {
            vec2 size = max(fwidth(vUv), 1e-4) * 1.5;
            float across = max(min(vUv.x + size.x * 0.5, 0.09) - max(vUv.x - size.x * 0.5, -0.09), 0.0) / size.x;
            vec2 ends = (vUv.y + vec2(-0.5, 0.5) * size.y) / 10.0;
            vec2 painted = floor(ends) * 0.4 + min(fract(ends), 0.4);
            return across * (painted.y - painted.x) * 10.0 / size.y;
        }

        // The strength of the direct sun at this point.
        float sunlight(vec3 n) {
            float s = mix(1.0, unshaded(n), uShadows) * uSunlight * (1.0 - 0.3 * uCloudCover * uCloudCover * step(vPosition.z, uCloudHeight));
            // The shadows of the clouds, where the way to the sun goes through them.
            float t = cloudDistance(vPosition, uSun);
            if (t > 0.0 && uShadows > 0.0) s *= 1.0 - 0.75 * uShadows * cloudShade(vPosition + uSun * t);
            return s;
        }

        // How warm a surface is by itself, before the sun heats it. base is its colour.
        float ownHeat(vec3 base, float water, float far) {
            float bright = dot(base, vec3(0.299, 0.587, 0.114));
            if (uKind == 1) return vUv.y > 0.0 ? vUv.y : 0.74;
            if (uKind == 2) return 0.30 + 0.10 * noise(vUv, 64.0);
            if (vColor.a >= 0.25) {
                if (vColor.a < 0.55) {
                    // A wall: windows mirror the cold sky, but some rooms behind them are heated.
                    float seen, open, window = windowAt(seen, open), room = random(mod(floor(vUv), 97.0));
                    return mix(0.43, mix(0.41, room > 0.82 && open < 0.5 ? 0.70 : 0.30 + 0.12 * room, seen), window);
                }
                return 0.40 + 0.14 * (1.0 - bright);   // roofs and other solid parts: dark ones soak up more
            }
            // The ground: plants stay cool, paving and bare earth are warmer, and water is even and cool.
            float green = clamp((base.g - max(base.r, base.b)) * 8.0, 0.0, 1.0);
            float solid = mix(0.34 + 0.16 * (1.0 - bright), 0.29, green);
            float grain = noise(vUv * max(floor(uTileSize / 3.0), 1.0), max(floor(uTileSize / 3.0), 1.0)) - 0.5;
            return mix(solid + grain * 0.07 * exp(-far / 500.0), 0.24, water);
        }

        void main() {
            float far = length(vPosition);
            vec3 dir = vPosition / max(far, 0.001);
            vec3 n = normalize(vNormal);
            vec3 base = vColor.rgb;
            float shine = 0.0;      // how much sky it mirrors
            float water = 0.0;
            if (uKind == 0 && vColor.a < 0.25) {
                vec4 g = texture(uGround, vUv);
                water = clamp((1.0 - g.a) * 2.0, 0.0, 1.0);
                base = g.rgb / max(g.a, 0.01);
                float rock = smoothstep(0.80, 0.62, n.z) * (1.0 - water);
                #ifdef SIMPLE
                base = mix(base, vec3(0.56, 0.48, 0.41), 0.65 * rock);
                #else
                // Fine grain, so that the ground close by is not one flat colour.
                float big = max(floor(uTileSize / 5.0), 1.0), small = max(floor(uTileSize / 0.35), 1.0);
                float grain = (noise(vUv * big, big) - 0.5) * 0.10 * exp(-far / 700.0) + (noise(vUv * small, small) - 0.5) * 0.12 * exp(-far / 45.0);
                // Nothing much grows on steep ground: bare rock, in layers.
                float layers = noise(vec2(0.5, (vPosition.z + uCameraHeight) * 0.06), 4096.0);
                base = mix(base, mix(base, vec3(0.56, 0.48, 0.41), 0.65) * (0.82 + 0.32 * layers), rock);
                base *= 1.0 + grain * (1.0 - water);
                #endif
                shine = water * 0.8;
            } else if (uKind == 0 && vColor.a < 0.55) {
                float seen, open, window = windowAt(seen, open);
                vec3 glass = vec3(0.25, 0.29, 0.33) * (1.0 + (random(mod(floor(vUv), 97.0)) - 0.5) * 0.5 * seen);
                base = mix(base, mix(glass, base * 0.35, open), window * 0.85);
                shine = window * 0.45 * (1.0 - open);
            } else if (uKind == 0 && vColor.a < 0.75) base = mix(base, vec3(0.76, 0.76, 0.75), lineAt());
            else if (uKind == 1) shine = vUv.x;
            #ifndef SIMPLE
            else if (uKind == 2) base *= 0.72 + 0.56 * noise(vUv, 64.0);
            #endif

            float haze = 1.0 - exp(-4.0 * pow(far / uSight, 2.0));
            if (uSensor != 0) {
                // The sun warms what it shines on, so shadows stay visible as cooler places.
                float warmed = 0.0;
                if (uLighting > 0 && uKind != 1) {
                    float d = max(dot(n, uSun), 0.0);
                    warmed = (d > 0.0 ? d * sunlight(n) : 0.0) * 0.09 * (1.0 - water * 0.9);
                }
                // A little shape, so that the sides of one warm thing can be told apart.
                float shape = uKind == 1 ? (n.z * 0.5 - 0.25) * 0.08 : 0.0;
                float heat = ownHeat(base, water, far) + warmed + shape;
                float cloudFar = cloudDistance(vec3(0.0), dir);
                if (cloudFar >= 0.0 && cloudFar < far) heat = mix(heat, CloudHeat, cloudAt(dir * cloudFar).x);
                float t = mix(heat, skyHeat(vec3(dir.xy, 0.0)), haze);
                oColor = heatColor(t + (random(gl_FragCoord.xy + float(uGrain) * 17.0) - 0.5) * 0.035);
                return;
            }

            vec3 light;
            if (uLighting == 0) light = vec3(0.80 + 0.16 * n.z + 0.05 * n.x);
            else {
                // The sky lights from above, the ground sends a little back, and the sun is slightly warm.
                vec3 ambient = mix(vec3(0.34, 0.33, 0.31), vec3(0.50, 0.54, 0.61), n.z * 0.5 + 0.5);
                float d = uKind == 2 ? max(dot(n, uSun) * 0.7 + 0.3, 0.0) : max(dot(n, uSun), 0.0);
                light = ambient * (1.0 + 0.14 * uCloudCover * uCloudCover) + vec3(0.72, 0.68, 0.60) * (d > 0.0 ? d * sunlight(n) : 0.0);
            }
            vec3 color = base * light;
            if (shine > 0.0) {
                vec3 r = reflect(dir, n);
                float edge = pow(1.0 - clamp(-dot(dir, n), 0.0, 1.0), 4.0);
                vec3 mirrored = r.z > 0.0 ? skyBehind(vPosition, r) : vec3(0.42, 0.43, 0.40);
                color = mix(color, mirrored, shine * (0.15 + 0.85 * edge));
            }
            // Clouds between the camera and the surface, as when it looks down through them.
            float cloudFar = cloudDistance(vec3(0.0), dir);
            if (cloudFar >= 0.0 && cloudFar < far) color = throughClouds(color, dir * cloudFar, cloudFar);
            oColor = vec4(mix(color, skyBehind(vec3(0.0), vec3(dir.xy, max(dir.z, 0.0))), haze), 1.0);
        }
        """;

    /// <summary>
    /// For the ground and the boxes of the faster levels of the simple picture. Light and haze are worked out for corners
    /// and not for pixels. GROUND: with the picture of the ground. CUT: only a part of a tile.
    /// </summary>
    public const string PlainVertex = """
        #version 450 core
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aUv;
        layout(location = 3) in vec4 aColor;
        uniform mat4 uModel, uViewProjection;
        uniform vec3 uSun;
        uniform vec4 uPart;
        uniform float uSight, uSunlight;
        out vec4 vLight;
        #ifdef GROUND
        out vec2 vUv;
        #endif
        void main() {
            vec4 p = uModel * vec4(aPosition, 1.0);
            vec3 n = mat3(uModel) * aNormal;
            vec3 light = mix(vec3(0.34, 0.33, 0.31), vec3(0.50, 0.54, 0.61), n.z * 0.5 + 0.5) + vec3(0.72, 0.68, 0.60) * max(dot(n, uSun), 0.0) * uSunlight;
            float q = length(p.xyz) / uSight, haze = 1.0 - exp(-4.0 * q * q);
            gl_Position = uViewProjection * p;
            #ifdef GROUND
            vUv = aUv;
            vLight = vec4(light, haze);
            #else
            vLight = vec4(mix(aColor.rgb * light, vec3(0.74, 0.80, 0.86), haze), 1.0);
            // The far sides of a box fall together to nothing.
            if (dot(n, p.xyz) > 0.0) gl_Position = vec4(0.0);
            #endif
            #ifdef CUT
            gl_ClipDistance[0] = aUv.x - uPart.x;
            gl_ClipDistance[1] = aUv.y - uPart.y;
            gl_ClipDistance[2] = uPart.z - aUv.x;
            gl_ClipDistance[3] = uPart.w - aUv.y;
            #endif
        }
        """;

    public const string PlainFragment = """
        #version 450 core
        in vec4 vLight;
        out vec4 oColor;
        #ifdef GROUND
        in vec2 vUv;
        uniform sampler2D uGround;
        void main() {
            vec4 g = texture(uGround, vUv);
            oColor = vec4(mix(g.rgb / max(g.a, 0.01) * vLight.rgb, vec3(0.74, 0.80, 0.86), vLight.a), 1.0);
        }
        #else
        void main() { oColor = vLight; }
        #endif
        """;

    public const string ShadowFragment = """
        #version 450 core
        void main() {}
        """;

    /// <summary>One triangle that covers the whole target.</summary>
    public const string ScreenVertex = """
        #version 450 core
        out vec2 vUv;
        void main() {
            vUv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
            gl_Position = vec4(vUv * 2.0 - 1.0, 0.0, 1.0);
        }
        """;

    public const string SkyFragment = "#version 450 core\n" + Sky + Thermal + """

        in vec2 vUv;
        out vec4 oColor;
        uniform vec3 uForward, uRight, uDown;
        void main() {
            vec2 q = vUv * 2.0 - 1.0;
            vec3 d = normalize(uForward + uRight * q.x + uDown * q.y);
            if (uSensor == 0) oColor = vec4(skyFrom(vec3(0.0), d), 1.0);
            else {
                float t = cloudDistance(vec3(0.0), d);
                oColor = heatColor(t < 0.0 ? skyHeat(d) : mix(skyHeat(d), CloudHeat, cloudAt(d * t).x * exp(-1.5 * pow(t / (uSight * 1.5), 2.0))));
            }
        }
        """;

    /// <summary>A small picture in the corner, for the map credits.</summary>
    public const string OverlayVertex = """
        #version 450 core
        uniform vec4 uRect;
        out vec2 vUv;
        void main() {
            vUv = vec2(gl_VertexID & 1, gl_VertexID >> 1);
            gl_Position = vec4(mix(uRect.xy, uRect.zw, vUv), 0.0, 1.0);
        }
        """;

    public const string OverlayFragment = """
        #version 450 core
        in vec2 vUv;
        out vec4 oColor;
        uniform sampler2D uPicture;
        void main() { oColor = texture(uPicture, vUv); }
        """;

    public const string OverlayTextVertex = """
        #version 450 core
        layout(location = 0) in vec2 aPosition;
        layout(location = 1) in vec2 aUv;
        layout(location = 2) in vec4 aColor;
        out vec2 vUv;
        out vec4 vColor;
        void main() {
            vUv = aUv;
            vColor = aColor;
            gl_Position = vec4(aPosition, 0.0, 1.0);
        }
        """;

    public const string OverlayTextFragment = """
        #version 450 core
        in vec2 vUv;
        in vec4 vColor;
        out vec4 oColor;
        uniform sampler2D uPicture;
        void main() { oColor = vColor * texture(uPicture, vUv).a; }
        """;

    /// <summary>
    /// Converts to NV12, which is what video encoders want. Doing it on the GPU means copying 1.5 bytes per pixel
    /// instead of 4. The first uSize.y rows are brightness, the rest are pairs of colour values (BT.709, video range).
    /// </summary>
    public const string Nv12Fragment = """
        #version 450 core
        uniform sampler2D uPicture;
        uniform ivec2 uSize;
        out float oValue;
        void main() {
            ivec2 p = ivec2(gl_FragCoord.xy);
            if (p.y < uSize.y) {
                vec3 c = texelFetch(uPicture, p, 0).rgb;
                oValue = (16.0 + 219.0 * dot(c, vec3(0.2126, 0.7152, 0.0722))) / 255.0;
            } else {
                vec2 uv = vec2((p.x / 2) * 2 + 1, (p.y - uSize.y) * 2 + 1) / vec2(uSize);
                vec3 c = texture(uPicture, uv).rgb;
                float v = (p.x & 1) == 0 ? dot(c, vec3(-0.1146, -0.3854, 0.5)) : dot(c, vec3(0.5, -0.4542, -0.0458));
                oValue = (128.0 + 224.0 * v) / 255.0;
            }
        }
        """;
}
