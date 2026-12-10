using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using GameDevice = FFXIVClientStructs.FFXIV.Client.Graphics.Kernel.Device;

namespace AetherUI;

/// <summary>
/// Blurred glass: a soft copy of the game's picture to draw behind a window, so the game shows through
/// without its detail fighting the text. Once a frame the finished game picture is copied, shrunk and
/// blurred on the graphics card into a small picture of our own, which a window then draws behind itself.
///
/// Everything the game had set up on the graphics card is put back exactly as it was found. If any step
/// fails, this switches itself off until the plugin is reloaded and windows fall back to plain glass.
/// </summary>
internal static unsafe class Backdrop
{
    /// <summary>Set by Fonts.Init: there is a game to copy from. The gallery never sets it.</summary>
    internal static bool Enabled;

    private static bool broken;
    private static int doneFrame = -1;
    private static bool doneOk;
    private static uint width, height;
    private static DXGI_FORMAT format;

    private static ID3D11Texture2D* full, soft;
    private static ID3D11ShaderResourceView* fullView, softView;
    private static ID3D11RenderTargetView* softTarget;
    private static ID3D11VertexShader* vertex;
    private static ID3D11PixelShader* pixel;
    private static ID3D11SamplerState* sampler;

    /// <summary>The blurred picture, for ImGui to draw. Only valid after Update returned true this frame.</summary>
    internal static nint Picture => (nint)softView;

    /// <summary>The size of the game's picture, to work out which part of it sits behind a window.</summary>
    internal static Vector2 Size => new(width, height);

    // A triangle that covers the screen, and a blur that reads the shrunk copies of the picture. The result
    // is written fully opaque: the game leaves its own see-through values in the picture, which would
    // otherwise make ours see-through in patches.
    private const string Shader = @"
Texture2D t : register(t0);
SamplerState s : register(s0);
struct V { float4 p : SV_Position; float2 uv : TEXCOORD0; };
V vs(uint id : SV_VertexID)
{
    V o;
    o.uv = float2((id << 1) & 2, id & 2);
    o.p = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}
float4 ps(V i) : SV_Target
{
    float w, h;
    t.GetDimensions(w, h);
    float2 px = float2(1 / w, 1 / h);
    float3 c = t.SampleLevel(s, i.uv, 3).rgb * 0.20;
    const float2 ring[8] = { float2(1, 0), float2(-1, 0), float2(0, 1), float2(0, -1),
                             float2(0.7, 0.7), float2(-0.7, 0.7), float2(0.7, -0.7), float2(-0.7, -0.7) };
    for (int k = 0; k < 8; k++)
    {
        c += t.SampleLevel(s, i.uv + ring[k] * px * 22, 3).rgb * 0.06;
        c += t.SampleLevel(s, i.uv + ring[k] * px * 52, 5).rgb * 0.04;
    }
    return float4(c, 1);
}";

    /// <summary>
    /// Makes this frame's blurred picture if it hasn't been made yet. False means there isn't one: draw
    /// plain glass instead.
    /// </summary>
    internal static bool Update()
    {
        if (!Enabled || broken) return false;
        int frame = ImGui.GetFrameCount();
        if (frame == doneFrame) return doneOk;
        doneFrame = frame;
        try { doneOk = Capture(); }
        catch (Exception) { doneOk = false; broken = true; }
        return doneOk;
    }

    private static bool Fail() { broken = true; return false; }

    private static bool Capture()
    {
        var game = GameDevice.Instance();
        if (game == null || game->SwapChain == null) return false;
        var swap = (IDXGISwapChain*)game->SwapChain->DXGISwapChain;
        var device = (ID3D11Device*)game->D3D11Forwarder;
        var context = (ID3D11DeviceContext*)game->D3D11DeviceContext;
        if (swap == null || device == null || context == null) return false;

        ID3D11Texture2D* back = null;
        var iid = new Guid("6f15aaf2-d208-4e89-9ab4-489535d34f9c"); // ID3D11Texture2D
        if (swap->GetBuffer(0, &iid, (void**)&back) < 0 || back == null) return Fail();
        try
        {
            D3D11_TEXTURE2D_DESC desc;
            back->GetDesc(&desc);
            if (desc.SampleDesc.Count != 1 || desc.Width < 64 || desc.Height < 64) return false; // not a picture we can copy as is
            if (!Ready(device, desc)) return Fail();

            context->CopySubresourceRegion((ID3D11Resource*)full, 0, 0, 0, 0, (ID3D11Resource*)back, 0, null);
            context->GenerateMips(fullView);
            Blur(context);
            return true;
        }
        finally { back->Release(); }
    }

    /// <summary>Makes what's needed, once, and again when the game's picture changes size.</summary>
    private static bool Ready(ID3D11Device* device, D3D11_TEXTURE2D_DESC back)
    {
        if (vertex == null && !Compile(device)) return false;
        if (full != null && back.Width == width && back.Height == height && back.Format == format) return true;
        ReleasePictures();
        (width, height, format) = (back.Width, back.Height, back.Format);

        var d = new D3D11_TEXTURE2D_DESC
        {
            Width = width, Height = height, MipLevels = 0, ArraySize = 1, Format = format,
            SampleDesc = new DXGI_SAMPLE_DESC { Count = 1, Quality = 0 },
            Usage = D3D11_USAGE.D3D11_USAGE_DEFAULT,
            BindFlags = (uint)(D3D11_BIND_FLAG.D3D11_BIND_RENDER_TARGET | D3D11_BIND_FLAG.D3D11_BIND_SHADER_RESOURCE),
            MiscFlags = (uint)D3D11_RESOURCE_MISC_FLAG.D3D11_RESOURCE_MISC_GENERATE_MIPS,
        };
        fixed (ID3D11Texture2D** p = &full) if (device->CreateTexture2D(&d, null, p) < 0) return false;
        fixed (ID3D11ShaderResourceView** p = &fullView) if (device->CreateShaderResourceView((ID3D11Resource*)full, null, p) < 0) return false;

        // The blurred copy is a quarter of the size each way: blur has no detail to lose, and it's cheap.
        d.Width = Math.Max(16, width / 4);
        d.Height = Math.Max(16, height / 4);
        d.MipLevels = 1;
        d.MiscFlags = 0;
        fixed (ID3D11Texture2D** p = &soft) if (device->CreateTexture2D(&d, null, p) < 0) return false;
        fixed (ID3D11ShaderResourceView** p = &softView) if (device->CreateShaderResourceView((ID3D11Resource*)soft, null, p) < 0) return false;
        fixed (ID3D11RenderTargetView** p = &softTarget) if (device->CreateRenderTargetView((ID3D11Resource*)soft, null, p) < 0) return false;
        return true;
    }

    private static bool Compile(ID3D11Device* device)
    {
        var source = System.Text.Encoding.ASCII.GetBytes(Shader);
        ID3DBlob* vs = null, ps = null;
        try
        {
            fixed (byte* src = source)
            fixed (byte* vsName = "vs"u8, psName = "ps"u8, vsTarget = "vs_4_0"u8, psTarget = "ps_4_0"u8)
            {
                if (DirectX.D3DCompile(src, (nuint)source.Length, null, null, null, (sbyte*)vsName, (sbyte*)vsTarget, 0, 0, &vs, null) < 0) return false;
                if (DirectX.D3DCompile(src, (nuint)source.Length, null, null, null, (sbyte*)psName, (sbyte*)psTarget, 0, 0, &ps, null) < 0) return false;
            }
            fixed (ID3D11VertexShader** p = &vertex) if (device->CreateVertexShader(vs->GetBufferPointer(), vs->GetBufferSize(), null, p) < 0) return false;
            fixed (ID3D11PixelShader** p = &pixel) if (device->CreatePixelShader(ps->GetBufferPointer(), ps->GetBufferSize(), null, p) < 0) return false;

            var sd = new D3D11_SAMPLER_DESC
            {
                Filter = D3D11_FILTER.D3D11_FILTER_MIN_MAG_MIP_LINEAR,
                AddressU = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressV = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                AddressW = D3D11_TEXTURE_ADDRESS_MODE.D3D11_TEXTURE_ADDRESS_CLAMP,
                MaxLOD = float.MaxValue,
            };
            fixed (ID3D11SamplerState** p = &sampler) return device->CreateSamplerState(&sd, p) >= 0;
        }
        finally
        {
            if (vs != null) vs->Release();
            if (ps != null) ps->Release();
        }
    }

    /// <summary>Draws the blur into our small picture, then puts the graphics card back as the game had it.</summary>
    private static void Blur(ID3D11DeviceContext* c)
    {
        // ---- what the game had, kept to put back
        const int Targets = 8;
        ID3D11RenderTargetView** oldTargets = stackalloc ID3D11RenderTargetView*[Targets];
        for (int i = 0; i < Targets; i++) oldTargets[i] = null;
        ID3D11DepthStencilView* oldDepth = null;
        c->OMGetRenderTargets(Targets, oldTargets, &oldDepth);
        uint viewports = 1;
        D3D11_VIEWPORT oldViewport;
        c->RSGetViewports(&viewports, &oldViewport);
        ID3D11RasterizerState* oldRaster = null;
        c->RSGetState(&oldRaster);
        ID3D11BlendState* oldBlend = null;
        float* oldFactor = stackalloc float[4];
        uint oldMask;
        c->OMGetBlendState(&oldBlend, oldFactor, &oldMask);
        ID3D11DepthStencilState* oldStencil = null;
        uint oldRef;
        c->OMGetDepthStencilState(&oldStencil, &oldRef);
        ID3D11InputLayout* oldLayout = null;
        c->IAGetInputLayout(&oldLayout);
        D3D_PRIMITIVE_TOPOLOGY oldTopology;
        c->IAGetPrimitiveTopology(&oldTopology);
        ID3D11VertexShader* oldVs = null;
        ID3D11PixelShader* oldPs = null;
        ID3D11GeometryShader* oldGs = null;
        ID3D11HullShader* oldHs = null;
        ID3D11DomainShader* oldDs = null;
        c->VSGetShader(&oldVs, null, null);
        c->PSGetShader(&oldPs, null, null);
        c->GSGetShader(&oldGs, null, null);
        c->HSGetShader(&oldHs, null, null);
        c->DSGetShader(&oldDs, null, null);
        ID3D11ShaderResourceView* oldView = null;
        c->PSGetShaderResources(0, 1, &oldView);
        ID3D11SamplerState* oldSampler = null;
        c->PSGetSamplers(0, 1, &oldSampler);

        // ---- ours
        var target = softTarget;
        c->OMSetRenderTargets(1, &target, null);
        var viewport = new D3D11_VIEWPORT { Width = Math.Max(16, width / 4), Height = Math.Max(16, height / 4), MaxDepth = 1 };
        c->RSSetViewports(1, &viewport);
        c->RSSetState(null);
        c->OMSetBlendState(null, null, 0xFFFFFFFF);
        c->OMSetDepthStencilState(null, 0);
        c->IASetInputLayout(null);
        c->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        c->VSSetShader(vertex, null, 0);
        c->PSSetShader(pixel, null, 0);
        c->GSSetShader(null, null, 0);
        c->HSSetShader(null, null, 0);
        c->DSSetShader(null, null, 0);
        var view = fullView;
        c->PSSetShaderResources(0, 1, &view);
        var smp = sampler;
        c->PSSetSamplers(0, 1, &smp);
        c->Draw(3, 0);

        // ---- back as it was
        c->PSSetSamplers(0, 1, &oldSampler);
        c->PSSetShaderResources(0, 1, &oldView);
        c->DSSetShader(oldDs, null, 0);
        c->HSSetShader(oldHs, null, 0);
        c->GSSetShader(oldGs, null, 0);
        c->PSSetShader(oldPs, null, 0);
        c->VSSetShader(oldVs, null, 0);
        c->IASetPrimitiveTopology(oldTopology);
        c->IASetInputLayout(oldLayout);
        c->OMSetDepthStencilState(oldStencil, oldRef);
        c->OMSetBlendState(oldBlend, oldFactor, oldMask);
        c->RSSetState(oldRaster);
        if (viewports > 0) c->RSSetViewports(1, &oldViewport);
        c->OMSetRenderTargets(Targets, oldTargets, oldDepth);

        // Asking for each of those took a hold on it, which has to be let go.
        if (oldSampler != null) oldSampler->Release();
        if (oldView != null) oldView->Release();
        if (oldDs != null) oldDs->Release();
        if (oldHs != null) oldHs->Release();
        if (oldGs != null) oldGs->Release();
        if (oldPs != null) oldPs->Release();
        if (oldVs != null) oldVs->Release();
        if (oldLayout != null) oldLayout->Release();
        if (oldStencil != null) oldStencil->Release();
        if (oldBlend != null) oldBlend->Release();
        if (oldRaster != null) oldRaster->Release();
        for (int i = 0; i < Targets; i++) if (oldTargets[i] != null) oldTargets[i]->Release();
        if (oldDepth != null) oldDepth->Release();
    }

    private static void ReleasePictures()
    {
        if (softTarget != null) { softTarget->Release(); softTarget = null; }
        if (softView != null) { softView->Release(); softView = null; }
        if (soft != null) { soft->Release(); soft = null; }
        if (fullView != null) { fullView->Release(); fullView = null; }
        if (full != null) { full->Release(); full = null; }
        width = height = 0;
    }

    internal static void Dispose()
    {
        Enabled = false;
        doneOk = false;
        doneFrame = -1;
        ReleasePictures();
        if (sampler != null) { sampler->Release(); sampler = null; }
        if (pixel != null) { pixel->Release(); pixel = null; }
        if (vertex != null) { vertex->Release(); vertex = null; }
        broken = false;
    }
}
