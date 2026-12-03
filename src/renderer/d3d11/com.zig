//! The parts of Direct3D 11, DXGI and the HLSL compiler the Direct3D 11
//! renderer uses, as plain COM vtable calls. Slot numbers and values come
//! from the Windows SDK headers (d3d11.h, dxgi.h, dxgi1_2.h, d3dcommon.h).
const std = @import("std");

pub const HRESULT = i32;
pub const BOOL = i32;
pub const UINT = u32;

pub fn succeeded(hr: HRESULT) bool {
    return hr >= 0;
}

pub const Error = error{Direct3DFailed};

/// Fail with a logged HRESULT.
pub fn check(hr: HRESULT, comptime what: []const u8) Error!void {
    if (hr >= 0) return;
    std.log.scoped(.d3d11).warn(what ++ " failed hr=0x{x:0>8}", .{@as(u32, @bitCast(hr))});
    return error.Direct3DFailed;
}

pub const GUID = extern struct {
    data1: u32,
    data2: u16,
    data3: u16,
    data4: [8]u8,
};

pub const IID_IDXGIDevice: GUID = .{ .data1 = 0x54ec77fa, .data2 = 0x1377, .data3 = 0x44e6, .data4 = .{ 0x8c, 0x32, 0x88, 0xfd, 0x5f, 0x44, 0xc8, 0x4c } };
pub const IID_IDXGIFactory2: GUID = .{ .data1 = 0x50c83a1c, .data2 = 0xe072, .data3 = 0x4c48, .data4 = .{ 0x87, 0xb0, 0x36, 0x30, 0xfa, 0x36, 0xa6, 0xd0 } };
pub const IID_IDXGISwapChain2: GUID = .{ .data1 = 0xa8be2ac4, .data2 = 0x199f, .data3 = 0x4946, .data4 = .{ 0xb3, 0x31, 0x79, 0x59, 0x9f, 0xb9, 0x8d, 0xe7 } };
pub const IID_ID3D11Texture2D: GUID = .{ .data1 = 0x6f15aaf2, .data2 = 0xd208, .data3 = 0x4e89, .data4 = .{ 0x9a, 0xb4, 0x48, 0x95, 0x35, 0xd3, 0x4f, 0x9c } };

/// Any COM object: a pointer to its vtable.
pub const IUnknown = extern struct {
    vtbl: [*]const *const anyopaque,

    pub fn method(self: anytype, comptime slot: usize, comptime F: type) F {
        const obj: *const IUnknown = @ptrCast(@alignCast(self));
        return @ptrCast(obj.vtbl[slot]);
    }

    pub fn queryInterface(self: anytype, iid: *const GUID, out: *?*anyopaque) HRESULT {
        const F = *const fn (@TypeOf(self), *const GUID, *?*anyopaque) callconv(.winapi) HRESULT;
        return method(self, 0, F)(self, iid, out);
    }

    pub fn release(self: anytype) void {
        const F = *const fn (@TypeOf(self)) callconv(.winapi) u32;
        _ = method(self, 2, F)(self);
    }
};

/// Release a COM object if it's set.
pub fn release(obj: anytype) void {
    if (obj) |o| IUnknown.release(o);
}

// Objects we only pass around.
pub const ID3D11Buffer = opaque {};
pub const ID3D11Texture2D = opaque {};
pub const ID3D11Resource = opaque {};
pub const ID3D11ShaderResourceView = opaque {};
pub const ID3D11RenderTargetView = opaque {};
pub const ID3D11InputLayout = opaque {};
pub const ID3D11VertexShader = opaque {};
pub const ID3D11PixelShader = opaque {};
pub const ID3D11BlendState = opaque {};
pub const ID3D11SamplerState = opaque {};
pub const ID3D11RasterizerState = opaque {};
pub const IDXGIAdapter = opaque {};

// -----------------------------------------------------------------------
// Enums and structs

pub const DXGI_FORMAT = enum(u32) {
    unknown = 0,
    r32g32b32a32_float = 0x2,
    r32g32_float = 0x10,
    r32g32_uint = 0x11,
    r8g8b8a8_typeless = 0x1b,
    r8g8b8a8_unorm = 0x1c,
    r8g8b8a8_unorm_srgb = 0x1d,
    r8g8b8a8_uint = 0x1e,
    r16g16_uint = 0x24,
    r16g16_sint = 0x26,
    r32_float = 0x29,
    r32_uint = 0x2a,
    r8_unorm = 0x3d,
    r8_uint = 0x3e,
    b8g8r8a8_unorm = 0x57,
    b8g8r8a8_typeless = 0x5a,
    b8g8r8a8_unorm_srgb = 0x5b,
    _,
};

pub const USAGE_DEFAULT: u32 = 0;
pub const USAGE_DYNAMIC: u32 = 2;

pub const BIND_VERTEX_BUFFER: u32 = 0x1;
pub const BIND_CONSTANT_BUFFER: u32 = 0x4;
pub const BIND_SHADER_RESOURCE: u32 = 0x8;
pub const BIND_RENDER_TARGET: u32 = 0x20;

pub const CPU_ACCESS_WRITE: u32 = 0x10000;
pub const MAP_WRITE_DISCARD: u32 = 4;

pub const SRV_DIMENSION_BUFFER: u32 = 1;
pub const SRV_DIMENSION_TEXTURE2D: u32 = 4;
pub const RTV_DIMENSION_TEXTURE2D: u32 = 4;

pub const INPUT_PER_VERTEX_DATA: u32 = 0;
pub const INPUT_PER_INSTANCE_DATA: u32 = 1;

pub const BLEND_ZERO: u32 = 1;
pub const BLEND_ONE: u32 = 2;
pub const BLEND_INV_SRC_ALPHA: u32 = 6;
pub const BLEND_OP_ADD: u32 = 1;
pub const COLOR_WRITE_ENABLE_ALL: u8 = 0xf;

pub const FILTER_MIN_MAG_MIP_POINT: u32 = 0;
pub const FILTER_MIN_MAG_MIP_LINEAR: u32 = 0x15;
pub const TEXTURE_ADDRESS_WRAP: u32 = 1;
pub const TEXTURE_ADDRESS_MIRROR: u32 = 2;
pub const TEXTURE_ADDRESS_CLAMP: u32 = 3;
pub const TEXTURE_ADDRESS_BORDER: u32 = 4;
pub const COMPARISON_NEVER: u32 = 1;

pub const FILL_SOLID: u32 = 3;
pub const CULL_NONE: u32 = 1;

pub const PRIMITIVE_TOPOLOGY_TRIANGLELIST: u32 = 4;
pub const PRIMITIVE_TOPOLOGY_TRIANGLESTRIP: u32 = 5;

pub const DRIVER_TYPE_HARDWARE: u32 = 1;
pub const DRIVER_TYPE_WARP: u32 = 5;
pub const CREATE_DEVICE_BGRA_SUPPORT: u32 = 0x20;
pub const SDK_VERSION: u32 = 7;
pub const FEATURE_LEVEL_10_0: u32 = 0xa000;
pub const FEATURE_LEVEL_10_1: u32 = 0xa100;
pub const FEATURE_LEVEL_11_0: u32 = 0xb000;
pub const FEATURE_LEVEL_11_1: u32 = 0xb100;

pub const DXGI_USAGE_RENDER_TARGET_OUTPUT: u32 = 0x20;
pub const DXGI_SCALING_STRETCH: u32 = 0;
pub const DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL: u32 = 3;
pub const DXGI_ALPHA_MODE_PREMULTIPLIED: u32 = 1;

pub const DXGI_SAMPLE_DESC = extern struct { Count: u32 = 1, Quality: u32 = 0 };

pub const BUFFER_DESC = extern struct {
    ByteWidth: u32,
    Usage: u32,
    BindFlags: u32,
    CPUAccessFlags: u32 = 0,
    MiscFlags: u32 = 0,
    StructureByteStride: u32 = 0,
};

pub const SUBRESOURCE_DATA = extern struct {
    pSysMem: ?*const anyopaque,
    SysMemPitch: u32 = 0,
    SysMemSlicePitch: u32 = 0,
};

pub const TEXTURE2D_DESC = extern struct {
    Width: u32,
    Height: u32,
    MipLevels: u32 = 1,
    ArraySize: u32 = 1,
    Format: DXGI_FORMAT,
    SampleDesc: DXGI_SAMPLE_DESC = .{},
    Usage: u32 = USAGE_DEFAULT,
    BindFlags: u32,
    CPUAccessFlags: u32 = 0,
    MiscFlags: u32 = 0,
};

/// D3D11_SHADER_RESOURCE_VIEW_DESC: a format, a dimension and a 16-byte
/// union; we use the BUFFER (FirstElement, NumElements) and TEXTURE2D
/// (MostDetailedMip, MipLevels) members.
pub const SHADER_RESOURCE_VIEW_DESC = extern struct {
    Format: DXGI_FORMAT,
    ViewDimension: u32,
    u: [4]u32 = .{ 0, 0, 0, 0 },
};

/// D3D11_RENDER_TARGET_VIEW_DESC: a format, a dimension and a 12-byte union.
pub const RENDER_TARGET_VIEW_DESC = extern struct {
    Format: DXGI_FORMAT,
    ViewDimension: u32,
    u: [3]u32 = .{ 0, 0, 0 },
};

pub const INPUT_ELEMENT_DESC = extern struct {
    SemanticName: [*:0]const u8,
    SemanticIndex: u32,
    Format: DXGI_FORMAT,
    InputSlot: u32,
    AlignedByteOffset: u32,
    InputSlotClass: u32,
    InstanceDataStepRate: u32,
};

pub const RENDER_TARGET_BLEND_DESC = extern struct {
    BlendEnable: BOOL = 0,
    SrcBlend: u32 = BLEND_ONE,
    DestBlend: u32 = BLEND_ZERO,
    BlendOp: u32 = BLEND_OP_ADD,
    SrcBlendAlpha: u32 = BLEND_ONE,
    DestBlendAlpha: u32 = BLEND_ZERO,
    BlendOpAlpha: u32 = BLEND_OP_ADD,
    RenderTargetWriteMask: u8 = COLOR_WRITE_ENABLE_ALL,
};

pub const BLEND_DESC = extern struct {
    AlphaToCoverageEnable: BOOL = 0,
    IndependentBlendEnable: BOOL = 0,
    RenderTarget: [8]RENDER_TARGET_BLEND_DESC = @splat(.{}),
};

pub const SAMPLER_DESC = extern struct {
    Filter: u32,
    AddressU: u32,
    AddressV: u32,
    AddressW: u32,
    MipLODBias: f32 = 0,
    MaxAnisotropy: u32 = 1,
    ComparisonFunc: u32 = COMPARISON_NEVER,
    BorderColor: [4]f32 = .{ 0, 0, 0, 0 },
    MinLOD: f32 = 0,
    MaxLOD: f32 = std.math.floatMax(f32),
};

pub const RASTERIZER_DESC = extern struct {
    FillMode: u32 = FILL_SOLID,
    CullMode: u32 = CULL_NONE,
    FrontCounterClockwise: BOOL = 0,
    DepthBias: i32 = 0,
    DepthBiasClamp: f32 = 0,
    SlopeScaledDepthBias: f32 = 0,
    DepthClipEnable: BOOL = 1,
    ScissorEnable: BOOL = 0,
    MultisampleEnable: BOOL = 0,
    AntialiasedLineEnable: BOOL = 0,
};

pub const VIEWPORT = extern struct {
    TopLeftX: f32 = 0,
    TopLeftY: f32 = 0,
    Width: f32,
    Height: f32,
    MinDepth: f32 = 0,
    MaxDepth: f32 = 1,
};

pub const MAPPED_SUBRESOURCE = extern struct {
    pData: ?*anyopaque = null,
    RowPitch: u32 = 0,
    DepthPitch: u32 = 0,
};

pub const BOX = extern struct {
    left: u32,
    top: u32,
    front: u32 = 0,
    right: u32,
    bottom: u32,
    back: u32 = 1,
};

pub const DXGI_SWAP_CHAIN_DESC1 = extern struct {
    Width: u32,
    Height: u32,
    Format: DXGI_FORMAT,
    Stereo: BOOL = 0,
    SampleDesc: DXGI_SAMPLE_DESC = .{},
    BufferUsage: u32 = DXGI_USAGE_RENDER_TARGET_OUTPUT,
    BufferCount: u32 = 2,
    Scaling: u32 = DXGI_SCALING_STRETCH,
    SwapEffect: u32 = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
    AlphaMode: u32 = DXGI_ALPHA_MODE_PREMULTIPLIED,
    Flags: u32 = 0,
};

// -----------------------------------------------------------------------
// Interfaces

const W = std.builtin.CallingConvention.winapi;

pub const ID3D11Device = opaque {
    pub fn createBuffer(self: *ID3D11Device, desc: *const BUFFER_DESC, data: ?*const SUBRESOURCE_DATA, out: *?*ID3D11Buffer) HRESULT {
        return IUnknown.method(self, 3, *const fn (*ID3D11Device, *const BUFFER_DESC, ?*const SUBRESOURCE_DATA, *?*ID3D11Buffer) callconv(W) HRESULT)(self, desc, data, out);
    }
    pub fn createTexture2D(self: *ID3D11Device, desc: *const TEXTURE2D_DESC, data: ?*const SUBRESOURCE_DATA, out: *?*ID3D11Texture2D) HRESULT {
        return IUnknown.method(self, 5, *const fn (*ID3D11Device, *const TEXTURE2D_DESC, ?*const SUBRESOURCE_DATA, *?*ID3D11Texture2D) callconv(W) HRESULT)(self, desc, data, out);
    }
    pub fn createShaderResourceView(self: *ID3D11Device, resource: *anyopaque, desc: ?*const SHADER_RESOURCE_VIEW_DESC, out: *?*ID3D11ShaderResourceView) HRESULT {
        return IUnknown.method(self, 7, *const fn (*ID3D11Device, *anyopaque, ?*const SHADER_RESOURCE_VIEW_DESC, *?*ID3D11ShaderResourceView) callconv(W) HRESULT)(self, resource, desc, out);
    }
    pub fn createRenderTargetView(self: *ID3D11Device, resource: *anyopaque, desc: ?*const RENDER_TARGET_VIEW_DESC, out: *?*ID3D11RenderTargetView) HRESULT {
        return IUnknown.method(self, 9, *const fn (*ID3D11Device, *anyopaque, ?*const RENDER_TARGET_VIEW_DESC, *?*ID3D11RenderTargetView) callconv(W) HRESULT)(self, resource, desc, out);
    }
    pub fn createInputLayout(self: *ID3D11Device, elements: [*]const INPUT_ELEMENT_DESC, count: u32, bytecode: *const anyopaque, len: usize, out: *?*ID3D11InputLayout) HRESULT {
        return IUnknown.method(self, 11, *const fn (*ID3D11Device, [*]const INPUT_ELEMENT_DESC, u32, *const anyopaque, usize, *?*ID3D11InputLayout) callconv(W) HRESULT)(self, elements, count, bytecode, len, out);
    }
    pub fn createVertexShader(self: *ID3D11Device, bytecode: *const anyopaque, len: usize, out: *?*ID3D11VertexShader) HRESULT {
        return IUnknown.method(self, 12, *const fn (*ID3D11Device, *const anyopaque, usize, ?*anyopaque, *?*ID3D11VertexShader) callconv(W) HRESULT)(self, bytecode, len, null, out);
    }
    pub fn createPixelShader(self: *ID3D11Device, bytecode: *const anyopaque, len: usize, out: *?*ID3D11PixelShader) HRESULT {
        return IUnknown.method(self, 15, *const fn (*ID3D11Device, *const anyopaque, usize, ?*anyopaque, *?*ID3D11PixelShader) callconv(W) HRESULT)(self, bytecode, len, null, out);
    }
    pub fn createBlendState(self: *ID3D11Device, desc: *const BLEND_DESC, out: *?*ID3D11BlendState) HRESULT {
        return IUnknown.method(self, 20, *const fn (*ID3D11Device, *const BLEND_DESC, *?*ID3D11BlendState) callconv(W) HRESULT)(self, desc, out);
    }
    pub fn createRasterizerState(self: *ID3D11Device, desc: *const RASTERIZER_DESC, out: *?*ID3D11RasterizerState) HRESULT {
        return IUnknown.method(self, 22, *const fn (*ID3D11Device, *const RASTERIZER_DESC, *?*ID3D11RasterizerState) callconv(W) HRESULT)(self, desc, out);
    }
    pub fn createSamplerState(self: *ID3D11Device, desc: *const SAMPLER_DESC, out: *?*ID3D11SamplerState) HRESULT {
        return IUnknown.method(self, 23, *const fn (*ID3D11Device, *const SAMPLER_DESC, *?*ID3D11SamplerState) callconv(W) HRESULT)(self, desc, out);
    }
    pub fn getFeatureLevel(self: *ID3D11Device) u32 {
        return IUnknown.method(self, 37, *const fn (*ID3D11Device) callconv(W) u32)(self);
    }
    pub fn getDeviceRemovedReason(self: *ID3D11Device) HRESULT {
        return IUnknown.method(self, 39, *const fn (*ID3D11Device) callconv(W) HRESULT)(self);
    }
    pub fn getImmediateContext(self: *ID3D11Device, out: *?*ID3D11DeviceContext) void {
        IUnknown.method(self, 40, *const fn (*ID3D11Device, *?*ID3D11DeviceContext) callconv(W) void)(self, out);
    }
};

pub const ID3D11DeviceContext = opaque {
    pub fn vsSetConstantBuffers(self: *ID3D11DeviceContext, slot: u32, buffers: []const ?*ID3D11Buffer) void {
        IUnknown.method(self, 7, *const fn (*ID3D11DeviceContext, u32, u32, [*]const ?*ID3D11Buffer) callconv(W) void)(self, slot, @intCast(buffers.len), buffers.ptr);
    }
    pub fn psSetShaderResources(self: *ID3D11DeviceContext, slot: u32, views: []const ?*ID3D11ShaderResourceView) void {
        IUnknown.method(self, 8, *const fn (*ID3D11DeviceContext, u32, u32, [*]const ?*ID3D11ShaderResourceView) callconv(W) void)(self, slot, @intCast(views.len), views.ptr);
    }
    pub fn psSetShader(self: *ID3D11DeviceContext, shader: ?*ID3D11PixelShader) void {
        IUnknown.method(self, 9, *const fn (*ID3D11DeviceContext, ?*ID3D11PixelShader, ?*anyopaque, u32) callconv(W) void)(self, shader, null, 0);
    }
    pub fn psSetSamplers(self: *ID3D11DeviceContext, slot: u32, samplers: []const ?*ID3D11SamplerState) void {
        IUnknown.method(self, 10, *const fn (*ID3D11DeviceContext, u32, u32, [*]const ?*ID3D11SamplerState) callconv(W) void)(self, slot, @intCast(samplers.len), samplers.ptr);
    }
    pub fn vsSetShader(self: *ID3D11DeviceContext, shader: ?*ID3D11VertexShader) void {
        IUnknown.method(self, 11, *const fn (*ID3D11DeviceContext, ?*ID3D11VertexShader, ?*anyopaque, u32) callconv(W) void)(self, shader, null, 0);
    }
    pub fn map(self: *ID3D11DeviceContext, resource: *anyopaque, subresource: u32, map_type: u32, flags: u32, out: *MAPPED_SUBRESOURCE) HRESULT {
        return IUnknown.method(self, 14, *const fn (*ID3D11DeviceContext, *anyopaque, u32, u32, u32, *MAPPED_SUBRESOURCE) callconv(W) HRESULT)(self, resource, subresource, map_type, flags, out);
    }
    pub fn unmap(self: *ID3D11DeviceContext, resource: *anyopaque, subresource: u32) void {
        IUnknown.method(self, 15, *const fn (*ID3D11DeviceContext, *anyopaque, u32) callconv(W) void)(self, resource, subresource);
    }
    pub fn psSetConstantBuffers(self: *ID3D11DeviceContext, slot: u32, buffers: []const ?*ID3D11Buffer) void {
        IUnknown.method(self, 16, *const fn (*ID3D11DeviceContext, u32, u32, [*]const ?*ID3D11Buffer) callconv(W) void)(self, slot, @intCast(buffers.len), buffers.ptr);
    }
    pub fn iaSetInputLayout(self: *ID3D11DeviceContext, layout: ?*ID3D11InputLayout) void {
        IUnknown.method(self, 17, *const fn (*ID3D11DeviceContext, ?*ID3D11InputLayout) callconv(W) void)(self, layout);
    }
    pub fn iaSetVertexBuffers(self: *ID3D11DeviceContext, slot: u32, buffers: []const ?*ID3D11Buffer, strides: []const u32, offsets: []const u32) void {
        IUnknown.method(self, 18, *const fn (*ID3D11DeviceContext, u32, u32, [*]const ?*ID3D11Buffer, [*]const u32, [*]const u32) callconv(W) void)(self, slot, @intCast(buffers.len), buffers.ptr, strides.ptr, offsets.ptr);
    }
    pub fn drawInstanced(self: *ID3D11DeviceContext, vertex_count: u32, instance_count: u32, start_vertex: u32, start_instance: u32) void {
        IUnknown.method(self, 21, *const fn (*ID3D11DeviceContext, u32, u32, u32, u32) callconv(W) void)(self, vertex_count, instance_count, start_vertex, start_instance);
    }
    pub fn iaSetPrimitiveTopology(self: *ID3D11DeviceContext, topology: u32) void {
        IUnknown.method(self, 24, *const fn (*ID3D11DeviceContext, u32) callconv(W) void)(self, topology);
    }
    pub fn vsSetShaderResources(self: *ID3D11DeviceContext, slot: u32, views: []const ?*ID3D11ShaderResourceView) void {
        IUnknown.method(self, 25, *const fn (*ID3D11DeviceContext, u32, u32, [*]const ?*ID3D11ShaderResourceView) callconv(W) void)(self, slot, @intCast(views.len), views.ptr);
    }
    pub fn vsSetSamplers(self: *ID3D11DeviceContext, slot: u32, samplers: []const ?*ID3D11SamplerState) void {
        IUnknown.method(self, 26, *const fn (*ID3D11DeviceContext, u32, u32, [*]const ?*ID3D11SamplerState) callconv(W) void)(self, slot, @intCast(samplers.len), samplers.ptr);
    }
    pub fn omSetRenderTargets(self: *ID3D11DeviceContext, views: []const ?*ID3D11RenderTargetView) void {
        IUnknown.method(self, 33, *const fn (*ID3D11DeviceContext, u32, [*]const ?*ID3D11RenderTargetView, ?*anyopaque) callconv(W) void)(self, @intCast(views.len), views.ptr, null);
    }
    pub fn omSetBlendState(self: *ID3D11DeviceContext, state: ?*ID3D11BlendState) void {
        const factor: [4]f32 = .{ 1, 1, 1, 1 };
        IUnknown.method(self, 35, *const fn (*ID3D11DeviceContext, ?*ID3D11BlendState, *const [4]f32, u32) callconv(W) void)(self, state, &factor, 0xffffffff);
    }
    pub fn rsSetState(self: *ID3D11DeviceContext, state: ?*ID3D11RasterizerState) void {
        IUnknown.method(self, 43, *const fn (*ID3D11DeviceContext, ?*ID3D11RasterizerState) callconv(W) void)(self, state);
    }
    pub fn rsSetViewports(self: *ID3D11DeviceContext, viewports: []const VIEWPORT) void {
        IUnknown.method(self, 44, *const fn (*ID3D11DeviceContext, u32, [*]const VIEWPORT) callconv(W) void)(self, @intCast(viewports.len), viewports.ptr);
    }
    pub fn copyResource(self: *ID3D11DeviceContext, dst: *anyopaque, src: *anyopaque) void {
        IUnknown.method(self, 47, *const fn (*ID3D11DeviceContext, *anyopaque, *anyopaque) callconv(W) void)(self, dst, src);
    }
    pub fn updateSubresource(self: *ID3D11DeviceContext, dst: *anyopaque, subresource: u32, box: ?*const BOX, data: *const anyopaque, row_pitch: u32, depth_pitch: u32) void {
        IUnknown.method(self, 48, *const fn (*ID3D11DeviceContext, *anyopaque, u32, ?*const BOX, *const anyopaque, u32, u32) callconv(W) void)(self, dst, subresource, box, data, row_pitch, depth_pitch);
    }
    pub fn clearRenderTargetView(self: *ID3D11DeviceContext, view: *ID3D11RenderTargetView, color: *const [4]f32) void {
        IUnknown.method(self, 50, *const fn (*ID3D11DeviceContext, *ID3D11RenderTargetView, *const [4]f32) callconv(W) void)(self, view, color);
    }
    pub fn clearState(self: *ID3D11DeviceContext) void {
        IUnknown.method(self, 110, *const fn (*ID3D11DeviceContext) callconv(W) void)(self);
    }
    pub fn flush(self: *ID3D11DeviceContext) void {
        IUnknown.method(self, 111, *const fn (*ID3D11DeviceContext) callconv(W) void)(self);
    }
};

pub const IDXGISwapChain1 = opaque {
    pub fn present(self: *IDXGISwapChain1, sync_interval: u32, flags: u32) HRESULT {
        return IUnknown.method(self, 8, *const fn (*IDXGISwapChain1, u32, u32) callconv(W) HRESULT)(self, sync_interval, flags);
    }
    pub fn getBuffer(self: *IDXGISwapChain1, index: u32, iid: *const GUID, out: *?*anyopaque) HRESULT {
        return IUnknown.method(self, 9, *const fn (*IDXGISwapChain1, u32, *const GUID, *?*anyopaque) callconv(W) HRESULT)(self, index, iid, out);
    }
    pub fn resizeBuffers(self: *IDXGISwapChain1, count: u32, width: u32, height: u32, format: DXGI_FORMAT, flags: u32) HRESULT {
        return IUnknown.method(self, 13, *const fn (*IDXGISwapChain1, u32, u32, u32, DXGI_FORMAT, u32) callconv(W) HRESULT)(self, count, width, height, format, flags);
    }
};

pub const DXGI_MATRIX_3X2_F = extern struct {
    _11: f32,
    _12: f32,
    _21: f32,
    _22: f32,
    _31: f32,
    _32: f32,
};

pub const IDXGISwapChain2 = opaque {
    pub fn setMatrixTransform(self: *IDXGISwapChain2, matrix: *const DXGI_MATRIX_3X2_F) HRESULT {
        return IUnknown.method(self, 34, *const fn (*IDXGISwapChain2, *const DXGI_MATRIX_3X2_F) callconv(W) HRESULT)(self, matrix);
    }
};

pub const IDXGIDevice = opaque {
    pub fn getAdapter(self: *IDXGIDevice, out: *?*IDXGIAdapter) HRESULT {
        return IUnknown.method(self, 7, *const fn (*IDXGIDevice, *?*IDXGIAdapter) callconv(W) HRESULT)(self, out);
    }
};

/// IDXGIAdapter::GetParent (IDXGIObject slot 6) gets the factory.
pub fn getParent(obj: anytype, iid: *const GUID, out: *?*anyopaque) HRESULT {
    return IUnknown.method(obj, 6, *const fn (@TypeOf(obj), *const GUID, *?*anyopaque) callconv(W) HRESULT)(obj, iid, out);
}

pub const IDXGIFactory2 = opaque {
    pub fn createSwapChainForComposition(self: *IDXGIFactory2, device: *anyopaque, desc: *const DXGI_SWAP_CHAIN_DESC1, out: *?*IDXGISwapChain1) HRESULT {
        return IUnknown.method(self, 24, *const fn (*IDXGIFactory2, *anyopaque, *const DXGI_SWAP_CHAIN_DESC1, ?*anyopaque, *?*IDXGISwapChain1) callconv(W) HRESULT)(self, device, desc, null, out);
    }
};

pub const ID3DBlob = opaque {
    pub fn bytes(self: *ID3DBlob) []const u8 {
        const ptr = IUnknown.method(self, 3, *const fn (*ID3DBlob) callconv(W) [*]const u8)(self);
        const len = IUnknown.method(self, 4, *const fn (*ID3DBlob) callconv(W) usize)(self);
        return ptr[0..len];
    }
};

// -----------------------------------------------------------------------
// Functions

pub extern "d3d11" fn D3D11CreateDevice(
    adapter: ?*IDXGIAdapter,
    driver_type: u32,
    software: ?*anyopaque,
    flags: u32,
    feature_levels: ?[*]const u32,
    feature_level_count: u32,
    sdk_version: u32,
    device: *?*ID3D11Device,
    feature_level: ?*u32,
    context: *?*ID3D11DeviceContext,
) callconv(.winapi) HRESULT;

/// D3DCompile, from d3dcompiler_47.dll (part of Windows 10 and later),
/// loaded on first use.
pub const D3DCompileFn = *const fn (
    src: [*]const u8,
    len: usize,
    name: ?[*:0]const u8,
    defines: ?*const anyopaque,
    include: ?*anyopaque,
    entry: [*:0]const u8,
    target: [*:0]const u8,
    flags1: u32,
    flags2: u32,
    code: *?*ID3DBlob,
    errors: *?*ID3DBlob,
) callconv(.winapi) HRESULT;

extern "kernel32" fn LoadLibraryExW(name: [*:0]const u16, file: ?*anyopaque, flags: u32) callconv(.winapi) ?*anyopaque;
extern "kernel32" fn GetProcAddress(module: *anyopaque, name: [*:0]const u8) callconv(.winapi) ?*const anyopaque;

pub fn loadD3DCompile() ?D3DCompileFn {
    const LOAD_LIBRARY_SEARCH_SYSTEM32 = 0x800;
    const dll = LoadLibraryExW(std.unicode.utf8ToUtf16LeStringLiteral("d3dcompiler_47.dll"), null, LOAD_LIBRARY_SEARCH_SYSTEM32) orelse return null;
    const f = GetProcAddress(dll, "D3DCompile") orelse return null;
    return @ptrCast(f);
}
