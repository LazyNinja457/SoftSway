using UnityEngine;

namespace SoftSway
{
    /// <summary>
    /// Wireframe outlines of the colliders, drawn on top of everything while the Soft Sway window is
    /// open, so item colliders can be lined up with the item and body colliders checked.
    /// Uses GL lines with Unity's built-in colored shader; allocates nothing per frame.
    /// </summary>
    internal static class ColliderGizmos
    {
        public static bool ShowItems = true;
        public static bool ShowBodies;
        public static bool ShowAlways;   // keep outlines on with the window closed (for lining items up)

        private static Material _mat;
        private static readonly Contacts Scratch = new Contacts();
        private static readonly Color ItemColor = new Color(0.2f, 1f, 0.35f, 0.9f);
        private static readonly Color HandColor = new Color(1f, 0.85f, 0.2f, 0.9f);
        private static readonly Color BodyColor = new Color(0.3f, 0.75f, 1f, 0.75f);
        private const int Segments = 20;

        public static void Draw(bool windowVisible)
        {
            if ((!windowVisible && !ShowAlways) || (!ShowItems && !ShowBodies)) return;
            Camera cam = Camera.current;
            if (cam == null || cam != Camera.main) return;
            if (!EnsureMaterial()) return;

            _mat.SetPass(0);
            GL.PushMatrix();
            GL.Begin(GL.LINES);

            if (ShowItems && KKAPI.Studio.StudioAPI.InsideStudio)
            {
                StudioColliders.BuildFrame();
                GL.Color(ItemColor);
                for (int i = 0; i < StudioColliders.BoxCount; i++) Box(StudioColliders.BoxWorldToLocal[i].inverse, StudioColliders.BoxHalf[i]);
                for (int i = 0; i < StudioColliders.CapCount; i++) Capsule(StudioColliders.CapA[i], StudioColliders.CapB[i], StudioColliders.CapR[i]);
            }

            if (ShowBodies)
            {
                for (int c = 0; c < SoftSwayController.All.Count; c++)
                {
                    SoftSwayController ctrl = SoftSwayController.All[c];
                    if (ctrl == null || ctrl.Flesh == null || ctrl.ChaControl == null || !ctrl.ChaControl.visibleAll) continue;
                    Scratch.Begin();
                    ctrl.Flesh.CollectColliders(Scratch, c, true, true, false);
                    for (int i = 0; i < Scratch.Count; i++)
                    {
                        GL.Color(Scratch.Key[i] % SoftFleshDeformer.KeyStride < SoftFleshDeformer.BodyKeyOffset ? HandColor : BodyColor);
                        Capsule(Scratch.A[i], Scratch.B[i], Scratch.R[i]);
                    }
                }
            }

            GL.End();
            GL.PopMatrix();
        }

        private static bool EnsureMaterial()
        {
            if (_mat != null) return true;
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (shader == null) return false;
            _mat = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            _mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            _mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            _mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            _mat.SetInt("_ZWrite", 0);
            _mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always); // visible through skin
            return true;
        }

        private static void Box(Matrix4x4 boxToWorld, Vector3 h)
        {
            for (int e = 0; e < 12; e++)
            {
                // 12 edges: 4 along each axis
                int axis = e / 4, k = e % 4;
                float s1 = (k & 1) == 0 ? -1f : 1f, s2 = (k & 2) == 0 ? -1f : 1f;
                Vector3 a, b;
                if (axis == 0) { a = new Vector3(-h.x, s1 * h.y, s2 * h.z); b = new Vector3(h.x, s1 * h.y, s2 * h.z); }
                else if (axis == 1) { a = new Vector3(s1 * h.x, -h.y, s2 * h.z); b = new Vector3(s1 * h.x, h.y, s2 * h.z); }
                else { a = new Vector3(s1 * h.x, s2 * h.y, -h.z); b = new Vector3(s1 * h.x, s2 * h.y, h.z); }
                GL.Vertex(boxToWorld.MultiplyPoint3x4(a));
                GL.Vertex(boxToWorld.MultiplyPoint3x4(b));
            }
        }

        private static void Capsule(Vector3 a, Vector3 b, float r)
        {
            Vector3 axis = b - a;
            float len = axis.magnitude;
            Vector3 up = len > 1e-5f ? axis / len : Vector3.up;
            Vector3 side = Vector3.Cross(up, Mathf.Abs(up.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 fwd = Vector3.Cross(up, side);

            Circle(a, side, fwd, r);
            if (len > 1e-5f)
            {
                Circle(b, side, fwd, r);
                for (int i = 0; i < 4; i++)
                {
                    Vector3 o = (i == 0 ? side : i == 1 ? -side : i == 2 ? fwd : -fwd) * r;
                    GL.Vertex(a + o);
                    GL.Vertex(b + o);
                }
            }
            // end caps (and a full sphere when a == b)
            Circle(a, side, up, r);
            Circle(a, fwd, up, r);
            if (len > 1e-5f)
            {
                Circle(b, side, up, r);
                Circle(b, fwd, up, r);
            }
        }

        private static void Circle(Vector3 c, Vector3 u, Vector3 v, float r)
        {
            Vector3 prev = c + u * r;
            for (int i = 1; i <= Segments; i++)
            {
                float t = i * (2f * Mathf.PI / Segments);
                Vector3 p = c + (u * Mathf.Cos(t) + v * Mathf.Sin(t)) * r;
                GL.Vertex(prev);
                GL.Vertex(p);
                prev = p;
            }
        }
    }
}
