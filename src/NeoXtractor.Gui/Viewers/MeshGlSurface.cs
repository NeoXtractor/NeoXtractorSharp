using System.Numerics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.OpenGL;
using Avalonia.OpenGL.Controls;
using Avalonia.Threading;
using Silk.NET.OpenGL;

namespace NeoXtractor.Gui.Viewers;

/// <summary>
/// GPU path for the mesh viewer. Avalonia hands out a GL context through
/// <see cref="OpenGlControlBase"/>; the model is uploaded once and a frame is a handful
/// of draw calls, so panning and zooming cost the same for a 300-triangle prop and a
/// 900k-triangle character.
///
/// Shading matches the software rasterizer (and the Python QRhi renderer): flat grey of
/// 0.8 modulated by <c>|n·z| * 0.6 + 0.4</c>. Face normals come from screen-space
/// derivatives, which reproduces the hard-edged look without a normal buffer.
/// </summary>
internal sealed class MeshGlSurface : OpenGlControlBase
{
    private const float Background = 59f / 255f;
    private const float GridShade = 76f / 255f;
    private const float WireShade = 204f / 255f;
    private static readonly Vector3 NormalColor = new(77f / 255f, 26f / 255f, 204f / 255f);

    private readonly object _sync = new();

    private GL? _gl;
    private bool _isEs;

    private uint _solidProgram;
    private uint _lineProgram;
    private int _solidMvp0;
    private int _solidMvp1;
    private int _solidMvp2;
    private int _solidMvp3;
    private int _lineMvp0;
    private int _lineMvp1;
    private int _lineMvp2;
    private int _lineMvp3;
    private int _lineColor;

    private uint _vao;
    private uint _posVbo;
    private uint _normalVbo;
    private uint _indexVbo;
    private uint _edgeVbo;
    private uint _gridVao;
    private uint _gridVbo;
    private int _gridVertexCount;

    private uint _edgeVao;
    private uint _normalVao;

    private int _triangleCount;
    private int _edgeCount;
    private int _vertexCount;
    private bool _hasNormals;

    // Off-screen multisampled target. Avalonia hands the control a plain framebuffer
    // and exposes no sample count, so the only way to get MSAA is to render into our
    // own FBO and resolve it back into that framebuffer.
    private uint _msaaFbo;
    private uint _msaaColorRbo;
    private uint _msaaDepthRbo;
    private uint _resolveFbo;
    private uint _resolveTex;
    private uint _resolveProgram;
    private int _resolveTextureLocation = -1;
    private uint _resolveVao;
    private int _targetWidth = -1;
    private int _targetHeight = -1;
    private int _targetSamples;
    private bool _multisampleActive;
    private bool _multisampleUnavailable;
    private int _msaaSamples = 4;

    // Geometry handed over by the control. Uploaded lazily on the render thread.
    private float[] _positions = [];
    private float[] _normals = [];
    private int[] _triangles = [];
    private int[] _edges = [];
    private int _geometryVersion;
    private int _uploadedVersion = -1;

    private Matrix4x4 _mvp = Matrix4x4.Identity;
    private Matrix4x4 _model = Matrix4x4.Identity;
    private bool _wireframe;
    private bool _drawNormals;

    public bool Ready { get; private set; }

    public bool Failed { get; private set; }

    public string? Diagnostics { get; private set; }

    /// <summary>What the driver actually gave us: "4x", "off" or "unavailable".</summary>
    public string MsaaStatus { get; private set; } = "off";

    /// <summary>Raised when the GL context arrives or goes away, on the UI thread.</summary>
    public event Action? StateChanged;

    public bool HasNormals => _hasNormals;

    /// <summary>
    /// Requested MSAA sample count; 0 turns it off. Clamped to what the driver reports
    /// and rebuilt on the next frame. Ignored when the context cannot provide a
    /// multisampled renderbuffer.
    /// </summary>
    public int MsaaSamples
    {
        get => _msaaSamples;
        set
        {
            var clamped = Math.Clamp(value, 0, 8);
            if (clamped == _msaaSamples)
            {
                return;
            }

            _msaaSamples = clamped;
            // A lower count may well be supported when the previous one was not.
            _multisampleUnavailable = false;
            if (Ready)
            {
                Dispatcher.UIThread.Post(RequestNextFrameRendering);
            }
        }
    }

    /// <summary>Wall time of the last draw, including a full pipeline flush. Only
    /// populated when NEOXT_GL_PROFILE=1, which is also what turns the flush on.</summary>
    public double LastFrameMs { get; private set; }

    private static readonly bool Profile = Environment.GetEnvironmentVariable("NEOXT_GL_PROFILE") == "1";
    private static readonly bool ForceGpu = Environment.GetEnvironmentVariable("NEOXT_GL_FORCE") == "1";

    private static bool IsSoftwareRenderer(string renderer) =>
        renderer.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase)
        || renderer.Contains("softpipe", StringComparison.OrdinalIgnoreCase)
        || renderer.Contains("swiftshader", StringComparison.OrdinalIgnoreCase)
        || renderer.Contains("software rasterizer", StringComparison.OrdinalIgnoreCase)
        || renderer.Contains("microsoft basic render", StringComparison.OrdinalIgnoreCase);

    /// <summary>Queues new geometry; the render thread uploads it on the next frame.</summary>
    public void SetGeometry(float[] positions, float[] normals, int[] triangles, int[] edges)
    {
        lock (_sync)
        {
            _positions = positions;
            _normals = normals;
            _triangles = triangles;
            _edges = edges;
            _hasNormals = normals.Length == positions.Length && positions.Length > 0;
            _geometryVersion++;
        }
    }

    public void UpdateFrame(Matrix4x4 mvp, Matrix4x4 model, bool wireframe, bool drawNormals)
    {
        lock (_sync)
        {
            _mvp = mvp;
            _model = model;
            _wireframe = wireframe;
            _drawNormals = drawNormals;
        }
    }

    protected override void OnOpenGlInit(GlInterface gl)
    {
        try
        {
            _gl = GL.GetApi(gl.GetProcAddress);
            var version = _gl.GetStringS(StringName.Version) ?? string.Empty;
            var renderer = _gl.GetStringS(StringName.Renderer) ?? string.Empty;
            _isEs = version.Contains("OpenGL ES", StringComparison.Ordinal);
            Diagnostics = $"{version} / {renderer}";

            // A software GL implementation (llvmpipe, SwiftShader, the Windows basic
            // renderer) rasterises on the CPU without our band scheduling, and measures
            // about 9x slower than the managed rasterizer. Keep the GPU path for real
            // hardware and hand these machines back to the software renderer.
            if (!ForceGpu && IsSoftwareRenderer(renderer))
            {
                Failed = true;
                Diagnostics += " | software renderer, using the CPU rasterizer";
                System.Diagnostics.Debug.WriteLine("Mesh GL: " + Diagnostics);
                Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
                return;
            }

            var prefix = _isEs ? "#version 300 es\n" : "#version 330 core\n";
            _solidProgram = BuildProgram(
                _gl,
                prefix + """
                layout(location = 0) in vec3 aPos;
                uniform vec4 uM0;
                uniform vec4 uM1;
                uniform vec4 uM2;
                uniform vec4 uM3;
                uniform vec4 uN0;
                uniform vec4 uN1;
                uniform vec4 uN2;
                uniform vec4 uN3;
                out vec3 vWorld;
                void main()
                {
                    mat4 mvp = mat4(uM0, uM1, uM2, uM3);
                    mat4 model = mat4(uN0, uN1, uN2, uN3);
                    vWorld = (model * vec4(aPos, 1.0)).xyz;
                    gl_Position = mvp * vec4(aPos, 1.0);
                }
                """,
                prefix + """
                precision highp float;
                in vec3 vWorld;
                out vec4 fragColor;
                void main()
                {
                    vec3 n = normalize(cross(dFdx(vWorld), dFdy(vWorld)));
                    float shade = abs(n.z) * 0.6 + 0.4;
                    fragColor = vec4(vec3(0.8) * shade, 1.0);
                }
                """);

            _lineProgram = BuildProgram(
                _gl,
                prefix + """
                layout(location = 0) in vec3 aPos;
                uniform vec4 uM0;
                uniform vec4 uM1;
                uniform vec4 uM2;
                uniform vec4 uM3;
                void main()
                {
                    gl_Position = mat4(uM0, uM1, uM2, uM3) * vec4(aPos, 1.0);
                }
                """,
                prefix + """
                precision highp float;
                uniform vec4 uColor;
                out vec4 fragColor;
                void main()
                {
                    fragColor = uColor;
                }
                """);

            _solidMvp0 = _gl.GetUniformLocation(_solidProgram, "uM0");
            _solidMvp1 = _gl.GetUniformLocation(_solidProgram, "uM1");
            _solidMvp2 = _gl.GetUniformLocation(_solidProgram, "uM2");
            _solidMvp3 = _gl.GetUniformLocation(_solidProgram, "uM3");
            _solidModel0 = _gl.GetUniformLocation(_solidProgram, "uN0");
            _solidModel1 = _gl.GetUniformLocation(_solidProgram, "uN1");
            _solidModel2 = _gl.GetUniformLocation(_solidProgram, "uN2");
            _solidModel3 = _gl.GetUniformLocation(_solidProgram, "uN3");
            _lineMvp0 = _gl.GetUniformLocation(_lineProgram, "uM0");
            _lineMvp1 = _gl.GetUniformLocation(_lineProgram, "uM1");
            _lineMvp2 = _gl.GetUniformLocation(_lineProgram, "uM2");
            _lineMvp3 = _gl.GetUniformLocation(_lineProgram, "uM3");
            _lineColor = _gl.GetUniformLocation(_lineProgram, "uColor");

            // Copies the resolved multisample image onto Avalonia's framebuffer. A
            // blit would be cheaper but is invalid when the destination itself is
            // multisampled, which Avalonia's own target may well be.
            _resolveProgram = BuildProgram(
                _gl,
                prefix + """
                out vec2 vUv;
                void main()
                {
                    vec2 p = vec2(float((gl_VertexID << 1) & 2), float(gl_VertexID & 2));
                    vUv = p;
                    gl_Position = vec4(p * 2.0 - 1.0, 0.0, 1.0);
                }
                """,
                prefix + """
                precision highp float;
                in vec2 vUv;
                uniform sampler2D uTex;
                out vec4 fragColor;
                void main()
                {
                    fragColor = texture(uTex, vUv);
                }
                """);
            _resolveTextureLocation = _gl.GetUniformLocation(_resolveProgram, "uTex");
            _resolveVao = _gl.GenVertexArray();

            BuildGrid(_gl);

            Ready = true;
            Diagnostics += " | shaders ok";
            Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
        }
        catch (Exception exception)
        {
            Failed = true;
            Diagnostics = exception.ToString();
            System.Diagnostics.Debug.WriteLine("Mesh GL init failed: " + exception);
        }
    }

    protected override void OnOpenGlLost()
    {
        Ready = false;
        _uploadedVersion = -1;
        _gl = null;
        ResetRenderTarget();
        Dispatcher.UIThread.Post(() => StateChanged?.Invoke());
    }

    protected override void OnOpenGlDeinit(GlInterface gl)
    {
        if (_gl is not null)
        {
            DeleteBuffers(_gl);
            ReleaseRenderTarget(_gl);
            if (_solidProgram != 0) { _gl.DeleteProgram(_solidProgram); _solidProgram = 0; }
            if (_lineProgram != 0) { _gl.DeleteProgram(_lineProgram); _lineProgram = 0; }
            if (_resolveProgram != 0) { _gl.DeleteProgram(_resolveProgram); _resolveProgram = 0; }
            if (_resolveVao != 0) { _gl.DeleteVertexArray(_resolveVao); _resolveVao = 0; }
            if (_gridVbo != 0) { _gl.DeleteBuffer(_gridVbo); _gridVbo = 0; }
            if (_gridVao != 0) { _gl.DeleteVertexArray(_gridVao); _gridVao = 0; }
        }

        Ready = false;
        _uploadedVersion = -1;
        ResetRenderTarget();
    }

    protected override unsafe void OnOpenGlRender(GlInterface gl, int fb)
    {
        if (!Ready || _gl is null)
        {
            return;
        }

        var g = _gl;
        var started = Profile ? System.Diagnostics.Stopwatch.StartNew() : null;
        var scaling = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
        var width = (uint)Math.Max(1, Math.Round(Bounds.Width * scaling));
        var height = (uint)Math.Max(1, Math.Round(Bounds.Height * scaling));

        float[] positions;
        float[] normals;
        int[] triangles;
        int[] edges;
        Matrix4x4 mvp;
        Matrix4x4 model;
        bool wireframe;
        bool drawNormals;
        int version;
        lock (_sync)
        {
            positions = _positions;
            normals = _normals;
            triangles = _triangles;
            edges = _edges;
            mvp = _mvp;
            model = _model;
            wireframe = _wireframe;
            drawNormals = _drawNormals;
            version = _geometryVersion;
        }

        var multisampled = EnsureRenderTarget(g, (int)width, (int)height);
        g.BindFramebuffer(FramebufferTarget.Framebuffer, multisampled ? _msaaFbo : (uint)fb);
        g.Viewport(0, 0, width, height);
        g.Disable(EnableCap.Blend);
        g.Enable(EnableCap.DepthTest);
        g.DepthFunc(DepthFunction.Lequal);
        g.DepthMask(true);
        g.Disable(EnableCap.ScissorTest);
        g.Disable(EnableCap.StencilTest);
        g.ColorMask(true, true, true, true);
        // Culling is left off: the Python renderer draws both windings and relies on
        // the depth buffer, so this keeps the GPU output comparable with it.
        g.Disable(EnableCap.CullFace);
        g.ClearColor(Background, Background, Background, 1f);
        g.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);

        if (version != _uploadedVersion)
        {
            Upload(g, positions, normals, triangles, edges);
            _uploadedVersion = version;
        }


        if (_gridVao != 0)
        {
            g.UseProgram(_lineProgram);
            SetMatrix(g, _lineMvp0, _lineMvp1, _lineMvp2, _lineMvp3, mvp);
            g.Uniform4(_lineColor, GridShade, GridShade, GridShade, 1f);
            g.BindVertexArray(_gridVao);
            g.DrawArrays(PrimitiveType.Lines, 0, (uint)_gridVertexCount);
        }

        if (_triangleCount > 0)
        {
            if (wireframe)
            {
                if (_edgeCount > 0)
                {
                    g.UseProgram(_lineProgram);
                    SetMatrix(g, _lineMvp0, _lineMvp1, _lineMvp2, _lineMvp3, mvp);
                    g.Uniform4(_lineColor, WireShade, WireShade, WireShade, 1f);
                    g.BindVertexArray(_edgeVao);
                    g.DrawArrays(PrimitiveType.Lines, 0, (uint)_edgeCount * 2);
                }
            }
            else
            {
                g.UseProgram(_solidProgram);
                SetMatrix(g, _solidMvp0, _solidMvp1, _solidMvp2, _solidMvp3, mvp);
                SetMatrix(g, _solidModel0, _solidModel1, _solidModel2, _solidModel3, model);
                g.BindVertexArray(_vao);
                g.DrawElements(PrimitiveType.Triangles, (uint)_triangleCount * 3, DrawElementsType.UnsignedInt, null);
            }
        }

        if (drawNormals && _hasNormals && _normalVao != 0)
        {
            g.UseProgram(_lineProgram);
            SetMatrix(g, _lineMvp0, _lineMvp1, _lineMvp2, _lineMvp3, mvp);
            g.Uniform4(_lineColor, NormalColor.X, NormalColor.Y, NormalColor.Z, 1f);
            g.BindVertexArray(_normalVao);
            g.DrawArrays(PrimitiveType.Lines, 0, (uint)_vertexCount * 2);
        }

        g.BindVertexArray(0);
        g.UseProgram(0);

        if (multisampled)
        {
            PresentResolve(g, (uint)fb, (int)width, (int)height);
        }

        if (started is not null)
        {
            g.Finish();
            started.Stop();
            LastFrameMs = started.Elapsed.TotalMilliseconds;
        }
    }

    private int _solidModel0;
    private int _solidModel1;
    private int _solidModel2;
    private int _solidModel3;

    /// <summary>
    /// Keeps the off-screen target in step with the drawable size and the requested
    /// sample count. Returns true when the scene should render into the multisampled
    /// FBO; false means the caller draws straight into Avalonia's framebuffer.
    /// </summary>
    private unsafe bool EnsureRenderTarget(GL g, int width, int height)
    {
        var wanted = _multisampleUnavailable ? 0 : ResolveSampleCount(g, _msaaSamples);
        if (width == _targetWidth && height == _targetHeight && wanted == _targetSamples)
        {
            return _multisampleActive;
        }

        ReleaseRenderTarget(g);
        _targetWidth = width;
        _targetHeight = height;
        _targetSamples = wanted;
        _multisampleActive = false;

        if (wanted < 2)
        {
            MsaaStatus = "off";
            return false;
        }

        try
        {
            _msaaFbo = g.GenFramebuffer();
            g.BindFramebuffer(FramebufferTarget.Framebuffer, _msaaFbo);

            _msaaColorRbo = g.GenRenderbuffer();
            g.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _msaaColorRbo);
            g.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)wanted,
                InternalFormat.Rgba8, (uint)width, (uint)height);
            g.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
                RenderbufferTarget.Renderbuffer, _msaaColorRbo);

            _msaaDepthRbo = g.GenRenderbuffer();
            g.BindRenderbuffer(RenderbufferTarget.Renderbuffer, _msaaDepthRbo);
            g.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, (uint)wanted,
                InternalFormat.DepthComponent24, (uint)width, (uint)height);
            g.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment,
                RenderbufferTarget.Renderbuffer, _msaaDepthRbo);

            var status = g.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
            if (status != GLEnum.FramebufferComplete)
            {
                throw new InvalidOperationException($"multisample framebuffer incomplete: {status}");
            }

            _resolveTex = g.GenTexture();
            g.BindTexture(TextureTarget.Texture2D, _resolveTex);
            g.TexImage2D(TextureTarget.Texture2D, 0, (int)InternalFormat.Rgba8, (uint)width, (uint)height,
                0, PixelFormat.Rgba, PixelType.UnsignedByte, (void*)0);
            g.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter,
                (int)TextureMinFilter.Nearest);
            g.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter,
                (int)TextureMagFilter.Nearest);
            g.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS,
                (int)TextureWrapMode.ClampToEdge);
            g.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT,
                (int)TextureWrapMode.ClampToEdge);

            _resolveFbo = g.GenFramebuffer();
            g.BindFramebuffer(FramebufferTarget.Framebuffer, _resolveFbo);
            g.FramebufferTexture2D(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
                TextureTarget.Texture2D, _resolveTex, 0);
            status = g.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
            if (status != GLEnum.FramebufferComplete)
            {
                throw new InvalidOperationException($"resolve framebuffer incomplete: {status}");
            }

            _multisampleActive = true;
            MsaaStatus = $"{wanted}x";
            return true;
        }
        catch (Exception exception)
        {
            // A driver that advertises samples but refuses this format should cost us
            // the anti-aliasing, not the whole hardware path.
            _multisampleUnavailable = true;
            ReleaseRenderTarget(g);
            _targetWidth = width;
            _targetHeight = height;
            _targetSamples = 0;
            MsaaStatus = "unavailable";
            Diagnostics += " | MSAA unavailable";
            System.Diagnostics.Debug.WriteLine($"Mesh GL: MSAA disabled ({exception.Message})");
            return false;
        }
    }

    private static int ResolveSampleCount(GL g, int requested)
    {
        if (requested < 2)
        {
            return 0;
        }

        Span<int> maxSamples = stackalloc int[1];
        g.GetInteger(GLEnum.MaxSamples, maxSamples);
        return maxSamples[0] < 2 ? 0 : Math.Min(requested, maxSamples[0]);
    }

    /// <summary>Resolves the multisampled renderbuffer and draws it over the whole
    /// viewport of Avalonia's framebuffer.</summary>
    private void PresentResolve(GL g, uint targetFbo, int width, int height)
    {
        g.BindFramebuffer(FramebufferTarget.ReadFramebuffer, _msaaFbo);
        g.BindFramebuffer(FramebufferTarget.DrawFramebuffer, _resolveFbo);
        g.BlitFramebuffer(0, 0, width, height, 0, 0, width, height,
            ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);

        g.BindFramebuffer(FramebufferTarget.Framebuffer, targetFbo);
        g.Viewport(0, 0, (uint)width, (uint)height);
        g.Disable(EnableCap.Blend);
        g.Disable(EnableCap.DepthTest);
        g.Disable(EnableCap.CullFace);
        g.Disable(EnableCap.ScissorTest);
        g.ColorMask(true, true, true, true);
        g.UseProgram(_resolveProgram);
        g.ActiveTexture(TextureUnit.Texture0);
        g.BindTexture(TextureTarget.Texture2D, _resolveTex);
        if (_resolveTextureLocation >= 0)
        {
            g.Uniform1(_resolveTextureLocation, 0);
        }

        g.BindVertexArray(_resolveVao);
        g.DrawArrays(PrimitiveType.Triangles, 0, 3);
        g.BindVertexArray(0);
        g.UseProgram(0);
    }

    private void ReleaseRenderTarget(GL g)
    {
        if (_msaaFbo != 0) { g.DeleteFramebuffer(_msaaFbo); _msaaFbo = 0; }
        if (_resolveFbo != 0) { g.DeleteFramebuffer(_resolveFbo); _resolveFbo = 0; }
        if (_msaaColorRbo != 0) { g.DeleteRenderbuffer(_msaaColorRbo); _msaaColorRbo = 0; }
        if (_msaaDepthRbo != 0) { g.DeleteRenderbuffer(_msaaDepthRbo); _msaaDepthRbo = 0; }
        if (_resolveTex != 0) { g.DeleteTexture(_resolveTex); _resolveTex = 0; }
        _multisampleActive = false;
    }

    private void ResetRenderTarget()
    {
        _msaaFbo = 0;
        _msaaColorRbo = 0;
        _msaaDepthRbo = 0;
        _resolveFbo = 0;
        _resolveTex = 0;
        _resolveProgram = 0;
        _resolveVao = 0;
        _resolveTextureLocation = -1;
        _targetWidth = -1;
        _targetHeight = -1;
        _targetSamples = 0;
        _multisampleActive = false;
        _multisampleUnavailable = false;
        MsaaStatus = "off";
    }

    /// <summary>
    /// Uploads a row-major <see cref="Matrix4x4"/> so that GL's column-vector product
    /// matches <see cref="Vector4.Transform(Vector4, Matrix4x4)"/>'s row-vector
    /// convention. GLSL reads the four <c>vec4</c> uniforms as columns, so row 0 of the
    /// managed matrix becomes column 0 here. Passing the rows in this order (instead of
    /// the more obvious transpose) is what keeps <c>w</c> correct; getting it wrong
    /// leaves positions intact but flips the sign of the view-space depth term.
    /// </summary>
    private static void SetMatrix(GL g, int c0, int c1, int c2, int c3, Matrix4x4 matrix)
    {
        if (c0 < 0)
        {
            return;
        }

        g.Uniform4(c0, matrix.M11, matrix.M12, matrix.M13, matrix.M14);
        g.Uniform4(c1, matrix.M21, matrix.M22, matrix.M23, matrix.M24);
        g.Uniform4(c2, matrix.M31, matrix.M32, matrix.M33, matrix.M34);
        g.Uniform4(c3, matrix.M41, matrix.M42, matrix.M43, matrix.M44);
    }

    private unsafe void Upload(GL g, float[] positions, float[] normals, int[] triangles, int[] edges)
    {
        DeleteBuffers(g);

        if (positions.Length == 0)
        {
            _triangleCount = 0;
            _edgeCount = 0;
            _vertexCount = 0;
            _hasNormals = false;
            return;
        }

        _vertexCount = positions.Length / 3;
        _triangleCount = triangles.Length / 3;

        _posVbo = g.GenBuffer();
        g.BindBuffer(BufferTargetARB.ArrayBuffer, _posVbo);
        fixed (float* pointer = positions)
        {
            g.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(positions.Length * sizeof(float)), pointer, BufferUsageARB.StaticDraw);
        }

        _vao = g.GenVertexArray();
        g.BindVertexArray(_vao);
        g.BindBuffer(BufferTargetARB.ArrayBuffer, _posVbo);
        g.EnableVertexAttribArray(0);
        g.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), null);

        if (triangles.Length > 0)
        {
            _indexVbo = g.GenBuffer();
            g.BindBuffer(BufferTargetARB.ElementArrayBuffer, _indexVbo);
            fixed (int* pointer = triangles)
            {
                g.BufferData(BufferTargetARB.ElementArrayBuffer, (nuint)(triangles.Length * sizeof(int)), pointer, BufferUsageARB.StaticDraw);
            }
        }

        if (edges.Length > 0)
        {
            var lineVertices = new float[edges.Length * 3];
            for (var i = 0; i < edges.Length; i++)
            {
                var v = edges[i] * 3;
                lineVertices[i * 3] = positions[v];
                lineVertices[i * 3 + 1] = positions[v + 1];
                lineVertices[i * 3 + 2] = positions[v + 2];
            }

            _edgeVbo = g.GenBuffer();
            _edgeVao = g.GenVertexArray();
            g.BindVertexArray(_edgeVao);
            g.BindBuffer(BufferTargetARB.ArrayBuffer, _edgeVbo);
            fixed (float* pointer = lineVertices)
            {
                g.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(lineVertices.Length * sizeof(float)), pointer, BufferUsageARB.StaticDraw);
            }
            g.EnableVertexAttribArray(0);
            g.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), null);
            _edgeCount = edges.Length / 2;
        }
        else
        {
            _edgeCount = 0;
        }

        _hasNormals = normals.Length == positions.Length && normals.Length > 0;
        if (_hasNormals)
        {
            // Two vertices per normal (base and tip), expanded on the CPU so the line
            // program only ever reads a position attribute.
            var normalLines = new float[positions.Length * 2];
            var vertices = positions.Length / 3;
            for (var i = 0; i < vertices; i++)
            {
                var s = i * 3;
                var d = i * 6;
                normalLines[d] = positions[s];
                normalLines[d + 1] = positions[s + 1];
                normalLines[d + 2] = positions[s + 2];
                normalLines[d + 3] = positions[s] + normals[s] * 0.1f;
                normalLines[d + 4] = positions[s + 1] + normals[s + 1] * 0.1f;
                normalLines[d + 5] = positions[s + 2] + normals[s + 2] * 0.1f;
            }

            _normalVbo = g.GenBuffer();
            _normalVao = g.GenVertexArray();
            g.BindVertexArray(_normalVao);
            g.BindBuffer(BufferTargetARB.ArrayBuffer, _normalVbo);
            fixed (float* pointer = normalLines)
            {
                g.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(normalLines.Length * sizeof(float)), pointer, BufferUsageARB.StaticDraw);
            }
            g.EnableVertexAttribArray(0);
            g.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), null);
        }

        g.BindVertexArray(0);
        g.BindBuffer(BufferTargetARB.ArrayBuffer, 0);
        g.BindBuffer(BufferTargetARB.ElementArrayBuffer, 0);
    }

    /// <summary>Static ground grid, port of gui.utils.rendering.grid(360, 10).</summary>
    private unsafe void BuildGrid(GL g)
    {
        const int steps = 10;
        const float half = 360f;
        var vertices = new float[steps * 4 * 3];
        var cursor = 0;
        for (var step = 0; step < steps; step++)
        {
            var t = steps == 1 ? 0f : -half + 2f * half * step / (steps - 1);
            vertices[cursor++] = t; vertices[cursor++] = 0f; vertices[cursor++] = -half;
            vertices[cursor++] = t; vertices[cursor++] = 0f; vertices[cursor++] = half;
            vertices[cursor++] = -half; vertices[cursor++] = 0f; vertices[cursor++] = t;
            vertices[cursor++] = half; vertices[cursor++] = 0f; vertices[cursor++] = t;
        }

        _gridVbo = g.GenBuffer();
        g.BindBuffer(BufferTargetARB.ArrayBuffer, _gridVbo);
        fixed (float* pointer = vertices)
        {
            g.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(vertices.Length * sizeof(float)), pointer, BufferUsageARB.StaticDraw);
        }

        _gridVao = g.GenVertexArray();
        g.BindVertexArray(_gridVao);
        g.BindBuffer(BufferTargetARB.ArrayBuffer, _gridVbo);
        g.EnableVertexAttribArray(0);
        g.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, 3 * sizeof(float), null);
        g.DisableVertexAttribArray(1);
        g.VertexAttrib4(1, 0f, 0f, 0f, 0f);
        g.BindVertexArray(0);
        _gridVertexCount = vertices.Length / 3;
    }

    private void DeleteBuffers(GL g)
    {
        if (_vao != 0) { g.DeleteVertexArray(_vao); _vao = 0; }
        if (_edgeVao != 0) { g.DeleteVertexArray(_edgeVao); _edgeVao = 0; }
        if (_normalVao != 0) { g.DeleteVertexArray(_normalVao); _normalVao = 0; }
        if (_posVbo != 0) { g.DeleteBuffer(_posVbo); _posVbo = 0; }
        if (_indexVbo != 0) { g.DeleteBuffer(_indexVbo); _indexVbo = 0; }
        if (_edgeVbo != 0) { g.DeleteBuffer(_edgeVbo); _edgeVbo = 0; }
        if (_normalVbo != 0) { g.DeleteBuffer(_normalVbo); _normalVbo = 0; }
    }

    private static uint BuildProgram(GL g, string vertexSource, string fragmentSource)
    {
        var vertex = CompileShader(g, ShaderType.VertexShader, vertexSource);
        var fragment = CompileShader(g, ShaderType.FragmentShader, fragmentSource);
        var program = g.CreateProgram();
        g.AttachShader(program, vertex);
        g.AttachShader(program, fragment);
        g.LinkProgram(program);
        var status = 0;
        g.GetProgram(program, ProgramPropertyARB.LinkStatus, new Span<int>(ref status));
        if (status == 0)
        {
            throw new InvalidOperationException("Link failed: " + g.GetProgramInfoLog(program));
        }
        g.DetachShader(program, vertex);
        g.DetachShader(program, fragment);
        g.DeleteShader(vertex);
        g.DeleteShader(fragment);
        return program;
    }

    private static uint CompileShader(GL g, ShaderType type, string source)
    {
        var shader = g.CreateShader(type);
        g.ShaderSource(shader, source);
        g.CompileShader(shader);
        var status = 0;
        g.GetShader(shader, ShaderParameterName.CompileStatus, new Span<int>(ref status));
        if (status == 0)
        {
            throw new InvalidOperationException($"Shader compile failed ({type}): " + g.GetShaderInfoLog(shader));
        }
        return shader;
    }
}
