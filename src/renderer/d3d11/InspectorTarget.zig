//! Where the terminal inspector draws on Windows: its own Direct3D 11
//! device and a swap chain for composition, which the app shows in a
//! SwapChainPanel like the terminal's. Dear ImGui's Direct3D 11 backend
//! draws into it on the app's UI thread (see apprt/embedded.zig).
const InspectorTarget = @This();

const std = @import("std");
const com = @import("com.zig");
const Direct3D11 = @import("../Direct3D11.zig");

device: *com.ID3D11Device,
context: *com.ID3D11DeviceContext,
swap_chain: *com.IDXGISwapChain1,
swap_chain2: ?*com.IDXGISwapChain2,
view: ?*com.ID3D11RenderTargetView = null,
size: [2]u32 = .{ 1, 1 },
applied_scale: f64 = 0,

/// The inspector's background, like the macOS app's.
const clear_color: [4]f32 = .{ 0x28.0 / 255.0, 0x2C.0 / 255.0, 0x34.0 / 255.0, 1.0 };

pub fn init() !InspectorTarget {
    var device: ?*com.ID3D11Device = null;
    var context: ?*com.ID3D11DeviceContext = null;
    try Direct3D11.createDevice(&device, &context);
    errdefer com.IUnknown.release(context.?);
    errdefer com.IUnknown.release(device.?);

    const swap_chain = try Direct3D11.createSwapChain(device.?);
    var swap_chain2: ?*anyopaque = null;
    if (com.IUnknown.queryInterface(swap_chain, &com.IID_IDXGISwapChain2, &swap_chain2) < 0) swap_chain2 = null;

    return .{
        .device = device.?,
        .context = context.?,
        .swap_chain = swap_chain,
        .swap_chain2 = @ptrCast(swap_chain2),
    };
}

pub fn deinit(self: *InspectorTarget) void {
    com.release(self.view);
    com.release(self.swap_chain2);
    com.IUnknown.release(self.swap_chain);
    self.context.clearState();
    self.context.flush();
    com.IUnknown.release(self.context);
    com.IUnknown.release(self.device);
    self.* = undefined;
}

/// Get ready to draw a frame of the given size in pixels, shown at the
/// given content scale: size the swap chain, bind its back buffer and
/// clear it.
pub fn begin(self: *InspectorTarget, width: u32, height: u32, scale: f64) !void {
    const w = @max(width, 1);
    const h = @max(height, 1);
    if (self.size[0] != w or self.size[1] != h) {
        // The back buffer can't be resized while a view of it exists.
        com.release(self.view);
        self.view = null;
        self.context.omSetRenderTargets(&.{null});
        try com.check(self.swap_chain.resizeBuffers(0, w, h, .unknown, 0), "ResizeBuffers");
        self.size = .{ w, h };
    }

    // Show the swap chain at one pixel per screen pixel.
    if (self.swap_chain2) |sc2| if (scale > 0 and scale != self.applied_scale) {
        const s: f32 = @floatCast(1 / scale);
        const matrix: com.DXGI_MATRIX_3X2_F = .{ ._11 = s, ._12 = 0, ._21 = 0, ._22 = s, ._31 = 0, ._32 = 0 };
        if (com.succeeded(sc2.setMatrixTransform(&matrix))) self.applied_scale = scale;
    };

    if (self.view == null) {
        var back: ?*anyopaque = null;
        try com.check(self.swap_chain.getBuffer(0, &com.IID_ID3D11Texture2D, &back), "GetBuffer");
        defer com.IUnknown.release(@as(*com.ID3D11Texture2D, @ptrCast(back.?)));
        var view: ?*com.ID3D11RenderTargetView = null;
        try com.check(self.device.createRenderTargetView(back.?, null, &view), "CreateRenderTargetView");
        self.view = view;
    }

    self.context.omSetRenderTargets(&.{self.view});
    self.context.clearRenderTargetView(self.view.?, &clear_color);
}

/// Show the frame. Doesn't wait for the display: the host paces frames,
/// and it calls this on its UI thread.
pub fn present(self: *InspectorTarget) !void {
    try com.check(self.swap_chain.present(0, 0), "Present");
}
