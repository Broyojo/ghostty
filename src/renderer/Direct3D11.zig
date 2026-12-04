//! Graphics API wrapper for Direct3D 11, the Windows renderer: the Windows
//! counterpart of Metal on macOS.
//!
//! Each surface gets its own D3D11 device (its immediate context belongs
//! to the surface's render thread) and a composition swap chain, which the
//! app shows in a SwapChainPanel (see `ghostty_surface_swap_chain`).
//! Frames render into an offscreen target, as with the other renderers,
//! which is then copied to the swap chain and presented: no CPU readback.
pub const Direct3D11 = @This();

const std = @import("std");
const builtin = @import("builtin");
const Allocator = std.mem.Allocator;

const shadertoy = @import("shadertoy.zig");
const font = @import("../font/main.zig");
const configpkg = @import("../config.zig");
const rendererpkg = @import("../renderer.zig");
const apprt = @import("../apprt.zig");
const com = @import("d3d11/com.zig");

pub const GraphicsAPI = Direct3D11;
pub const Device = @import("d3d11/Device.zig");
pub const Target = @import("d3d11/Target.zig");
pub const Frame = @import("d3d11/Frame.zig");
pub const RenderPass = @import("d3d11/RenderPass.zig");
pub const Pipeline = @import("d3d11/Pipeline.zig");
const bufferpkg = @import("d3d11/buffer.zig");
pub const Buffer = bufferpkg.Buffer;
pub const Sampler = @import("d3d11/Sampler.zig");
pub const Texture = @import("d3d11/Texture.zig");
pub const shaders = @import("d3d11/shaders.zig");

const Renderer = rendererpkg.GenericRenderer(Direct3D11);

const log = std.log.scoped(.d3d11);

/// Custom shaders are translated to HLSL (shadertoy.zig).
pub const custom_shader_target: shadertoy.Target = .hlsl;
/// Like Metal, textures have their origin at the top left.
pub const custom_shader_y_is_down = true;

/// Frames in flight.
pub const swap_chain_count = 3;

/// Alpha blending mode
blending: configpkg.Config.AlphaBlending,

device: *com.ID3D11Device,
context: *com.ID3D11DeviceContext,

/// The composition swap chain the app displays.
swap_chain: *com.IDXGISwapChain1,
swap_chain_size: [2]usize = .{ 1, 1 },

/// For scaling the swap chain to the display: a SwapChainPanel shows one
/// swap chain pixel per DIP, so at 150% the swap chain (in pixels) is
/// scaled by 1/1.5 to land one pixel per pixel. Null on Windows 8.0.
swap_chain2: ?*com.IDXGISwapChain2,
rt_surface: *apprt.Surface,
applied_scale: [2]f32 = .{ 0, 0 },

/// States every render pass uses.
rasterizer: *com.ID3D11RasterizerState,
/// s0: linear, clamped to the edge. s1: linear, transparent outside.
samplers: [2]*com.ID3D11SamplerState,

/// The surface size in pixels (setViewport).
size: [2]u32 = .{ 0, 0 },

/// For testing recovery: GHOSTTY_D3D11_TEST_DEVICE_LOSS=<n> pretends the
/// device is lost once, after n frames. (Losing a real device, e.g. by
/// restarting the GPU, can take the whole desktop with it.)
test_loss_after: ?u32 = null,
frames: u32 = 0,

pub fn init(
    alloc: Allocator,
    app_device: *const Device,
    opts: rendererpkg.Options,
) !Direct3D11 {
    _ = app_device;
    const objects = try Objects.create();
    const test_loss_after: ?u32 = test_loss: {
        const value = @import("../global.zig").environ().getAlloc(alloc, "GHOSTTY_D3D11_TEST_DEVICE_LOSS") catch break :test_loss null;
        defer alloc.free(value);
        break :test_loss std.fmt.parseInt(u32, value, 10) catch null;
    };
    return .{
        .test_loss_after = test_loss_after,
        .blending = opts.config.blending,
        .device = objects.device,
        .context = objects.context,
        .swap_chain = objects.swap_chain,
        .swap_chain2 = objects.swap_chain2,
        .rt_surface = opts.rt_surface,
        .rasterizer = objects.rasterizer,
        .samplers = objects.samplers,
    };
}

/// Everything tied to the device, created together (at init, and again
/// when the device is lost).
const Objects = struct {
    device: *com.ID3D11Device,
    context: *com.ID3D11DeviceContext,
    swap_chain: *com.IDXGISwapChain1,
    swap_chain2: ?*com.IDXGISwapChain2,
    rasterizer: *com.ID3D11RasterizerState,
    samplers: [2]*com.ID3D11SamplerState,

    fn create() !Objects {
        var device: ?*com.ID3D11Device = null;
        var context: ?*com.ID3D11DeviceContext = null;
        createDevice(&device, &context) catch |err| {
            log.err("couldn't create a Direct3D 11 device err={}", .{err});
            return err;
        };
        errdefer com.IUnknown.release(context.?);
        errdefer com.IUnknown.release(device.?);

        const swap_chain = try createSwapChain(device.?);
        errdefer com.IUnknown.release(swap_chain);

        var swap_chain2: ?*anyopaque = null;
        if (com.IUnknown.queryInterface(swap_chain, &com.IID_IDXGISwapChain2, &swap_chain2) < 0) swap_chain2 = null;
        errdefer com.release(@as(?*com.IDXGISwapChain2, @ptrCast(swap_chain2)));

        var rasterizer: ?*com.ID3D11RasterizerState = null;
        try com.check(device.?.createRasterizerState(&.{}, &rasterizer), "CreateRasterizerState");
        errdefer com.IUnknown.release(rasterizer.?);

        const clamp: Sampler = try .init(.{ .device = device.? });
        errdefer clamp.deinit();
        const border: Sampler = try .init(.{ .device = device.?, .address = com.TEXTURE_ADDRESS_BORDER });

        return .{
            .device = device.?,
            .context = context.?,
            .swap_chain = swap_chain,
            .swap_chain2 = @ptrCast(swap_chain2),
            .rasterizer = rasterizer.?,
            .samplers = .{ clamp.sampler, border.sampler },
        };
    }
};

/// Whether the device was lost: removed or reset by a driver update, a
/// GPU reset (Windows restarts a hung GPU) or the GPU going away. Every
/// object made with it is then dead.
pub fn deviceLost(self: *Direct3D11) bool {
    if (self.test_loss_after) |n| if (self.frames >= n) {
        self.test_loss_after = null;
        log.warn("pretending the device was lost (GHOSTTY_D3D11_TEST_DEVICE_LOSS)", .{});
        return true;
    };
    return self.device.getDeviceRemovedReason() < 0;
}

/// Replace a lost device and everything made from it here. The generic
/// renderer releases and rebuilds its own GPU resources around this, and
/// the host shows the new swap chain (ghostty_surface_swap_chain) when it
/// hears the renderer is healthy again.
pub fn recoverDevice(self: *Direct3D11) !void {
    const reason = self.device.getDeviceRemovedReason();
    log.warn("Direct3D device lost reason=0x{x:0>8}, recreating it", .{@as(u32, @bitCast(reason))});
    const objects = try Objects.create();
    self.releaseObjects();
    self.device = objects.device;
    self.context = objects.context;
    self.swap_chain = objects.swap_chain;
    self.swap_chain2 = objects.swap_chain2;
    self.rasterizer = objects.rasterizer;
    self.samplers = objects.samplers;
    self.swap_chain_size = .{ 1, 1 };
    self.applied_scale = .{ 0, 0 };
}

fn releaseObjects(self: *Direct3D11) void {
    for (self.samplers) |s| com.IUnknown.release(s);
    com.IUnknown.release(self.rasterizer);
    com.release(self.swap_chain2);
    com.IUnknown.release(self.swap_chain);
    self.context.clearState();
    self.context.flush();
    com.IUnknown.release(self.context);
    com.IUnknown.release(self.device);
}

/// The GPU, or failing that WARP (Direct3D's software renderer), so that
/// there's always something to draw with, even without a GPU driver.
pub fn createDevice(device: *?*com.ID3D11Device, context: *?*com.ID3D11DeviceContext) !void {
    const levels = [_]u32{
        com.FEATURE_LEVEL_11_1,
        com.FEATURE_LEVEL_11_0,
        com.FEATURE_LEVEL_10_1,
        com.FEATURE_LEVEL_10_0,
    };
    for ([_]u32{ com.DRIVER_TYPE_HARDWARE, com.DRIVER_TYPE_WARP }) |driver| {
        var level: u32 = 0;
        const hr = com.D3D11CreateDevice(
            null,
            driver,
            null,
            com.CREATE_DEVICE_BGRA_SUPPORT,
            &levels,
            levels.len,
            com.SDK_VERSION,
            device,
            &level,
            context,
        );
        if (com.succeeded(hr)) {
            log.info("Direct3D 11 device driver={s} feature_level=0x{x}", .{
                if (driver == com.DRIVER_TYPE_HARDWARE) "hardware" else "warp",
                level,
            });
            return;
        }
        log.warn("D3D11CreateDevice failed driver={d} hr=0x{x:0>8}", .{ driver, @as(u32, @bitCast(hr)) });
    }
    return error.Direct3DFailed;
}

/// A swap chain for composition, which the app attaches to a
/// SwapChainPanel. Premultiplied alpha, so background-opacity works.
pub fn createSwapChain(device: *com.ID3D11Device) !*com.IDXGISwapChain1 {
    var dxgi_device: ?*anyopaque = null;
    try com.check(com.IUnknown.queryInterface(device, &com.IID_IDXGIDevice, &dxgi_device), "QueryInterface(IDXGIDevice)");
    defer com.release(@as(?*com.IDXGIDevice, @ptrCast(dxgi_device)));

    var adapter: ?*com.IDXGIAdapter = null;
    try com.check(@as(*com.IDXGIDevice, @ptrCast(dxgi_device.?)).getAdapter(&adapter), "GetAdapter");
    defer com.release(adapter);

    var factory: ?*anyopaque = null;
    try com.check(com.getParent(adapter.?, &com.IID_IDXGIFactory2, &factory), "GetParent(IDXGIFactory2)");
    const factory2: *com.IDXGIFactory2 = @ptrCast(factory.?);
    defer com.IUnknown.release(factory2);

    var swap_chain: ?*com.IDXGISwapChain1 = null;
    try com.check(factory2.createSwapChainForComposition(device, &.{
        .Width = 1,
        .Height = 1,
        .Format = .b8g8r8a8_unorm,
    }, &swap_chain), "CreateSwapChainForComposition");
    return swap_chain.?;
}

pub fn deinit(self: *Direct3D11) void {
    self.releaseObjects();
    self.* = undefined;
}

/// The swap chain for the app to display (an IDXGISwapChain1).
pub fn swapChain(self: *const Direct3D11) *anyopaque {
    return self.swap_chain;
}

/// The generic renderer tells us the surface size here.
pub fn setViewport(self: *Direct3D11, width: u32, height: u32) void {
    self.size = .{ width, height };
}

/// Get the current size of the runtime surface.
pub fn surfaceSize(self: *const Direct3D11) !struct { width: u32, height: u32 } {
    return .{ .width = self.size[0], .height = self.size[1] };
}

pub fn drawFrameStart(self: *Direct3D11) void {
    _ = self;
}

pub fn drawFrameEnd(self: *Direct3D11) void {
    _ = self;
}

pub fn initShaders(
    self: *const Direct3D11,
    alloc: Allocator,
    custom_shaders: []const [:0]const u8,
) !shaders.Shaders {
    return try shaders.Shaders.init(alloc, self.device, custom_shaders);
}

/// Initialize a new render target which can be presented by this API.
pub fn initTarget(self: *const Direct3D11, width: usize, height: usize) !Target {
    return Target.init(.{
        .device = self.device,
        .width = width,
        .height = height,
        // Writing through an sRGB view makes Direct3D encode the pixels
        // after blending, so blending happens in linear space.
        .srgb = self.blending.isLinear(),
    });
}

/// Present a rendered target: copy it into the swap chain (resizing the
/// swap chain to match first) and present, waiting for the next vertical
/// blank, which paces rendering to the display like Metal's display link.
pub fn present(self: *Direct3D11, target: Target) !void {
    if (self.swap_chain_size[0] != target.width or self.swap_chain_size[1] != target.height) {
        try com.check(self.swap_chain.resizeBuffers(
            0,
            @intCast(@max(target.width, 1)),
            @intCast(@max(target.height, 1)),
            .unknown,
            0,
        ), "ResizeBuffers");
        self.swap_chain_size = .{ target.width, target.height };
    }

    // Show the swap chain at one pixel per screen pixel.
    const scale = self.rt_surface.content_scale;
    if (self.swap_chain2) |sc2| if (scale.x > 0 and scale.y > 0 and
        (scale.x != self.applied_scale[0] or scale.y != self.applied_scale[1]))
    {
        const matrix: com.DXGI_MATRIX_3X2_F = .{ ._11 = 1 / scale.x, ._12 = 0, ._21 = 0, ._22 = 1 / scale.y, ._31 = 0, ._32 = 0 };
        if (com.succeeded(sc2.setMatrixTransform(&matrix))) self.applied_scale = .{ scale.x, scale.y };
    };

    var back: ?*anyopaque = null;
    try com.check(self.swap_chain.getBuffer(0, &com.IID_ID3D11Texture2D, &back), "GetBuffer");
    defer com.IUnknown.release(@as(*com.ID3D11Texture2D, @ptrCast(back.?)));
    self.context.copyResource(back.?, target.texture);

    try com.check(self.swap_chain.present(1, 0), "Present");
    self.frames +|= 1;
}

// -----------------------------------------------------------------------
// Resource options

/// Returns the options to use when constructing buffers.
pub inline fn bufferOptions(self: Direct3D11) bufferpkg.Options {
    return .{ .device = self.device, .context = self.context };
}

pub const instanceBufferOptions = bufferOptions;
pub const fgBufferOptions = bufferOptions;
pub const bgBufferOptions = bufferOptions;
pub const imageBufferOptions = bufferOptions;
pub const bgImageBufferOptions = bufferOptions;

pub inline fn uniformBufferOptions(self: Direct3D11) bufferpkg.Options {
    return .{ .device = self.device, .context = self.context, .kind = .constant };
}

/// Returns the options to use when constructing textures (custom shader
/// render targets).
pub inline fn textureOptions(self: Direct3D11) Texture.Options {
    return .{
        .device = self.device,
        .context = self.context,
        .format = .r8g8b8a8_unorm_srgb,
        .bytes_per_pixel = 4,
        .render_target = true,
    };
}

/// Returns the options to use when constructing samplers.
pub inline fn samplerOptions(self: Direct3D11) Sampler.Options {
    return .{ .device = self.device };
}

/// Pixel format for image texture options.
pub const ImageTextureFormat = enum {
    /// 1 byte per pixel grayscale.
    gray,
    /// 4 bytes per pixel RGBA.
    rgba,
    /// 4 bytes per pixel BGRA.
    bgra,
};

/// Returns the options to use when constructing textures for images.
pub inline fn imageTextureOptions(
    self: Direct3D11,
    format: ImageTextureFormat,
    srgb: bool,
) Texture.Options {
    return .{
        .device = self.device,
        .context = self.context,
        .format = switch (format) {
            .gray => .r8_unorm,
            .rgba => if (srgb) .r8g8b8a8_unorm_srgb else .r8g8b8a8_unorm,
            .bgra => if (srgb) .b8g8r8a8_unorm_srgb else .b8g8r8a8_unorm,
        },
        .bytes_per_pixel = if (format == .gray) 1 else 4,
    };
}

/// Initializes a Texture suitable for the provided font atlas.
pub fn initAtlasTexture(
    self: *const Direct3D11,
    atlas: *const font.Atlas,
) Texture.Error!Texture {
    const format: com.DXGI_FORMAT, const bpp: u32 = switch (atlas.format) {
        .grayscale => .{ .r8_unorm, 1 },
        // FreeType's color glyphs are premultiplied sRGB BGRA, which
        // mustn't be decoded as sRGB (that assumes straight alpha).
        .bgra => .{ .b8g8r8a8_unorm, 4 },
        else => @panic("unsupported atlas format for Direct3D 11 texture"),
    };
    return try Texture.init(.{
        .device = self.device,
        .context = self.context,
        .format = format,
        .bytes_per_pixel = bpp,
    }, atlas.size, atlas.size, null);
}

/// Begin a frame.
pub inline fn beginFrame(
    self: *const Direct3D11,
    renderer: *Renderer,
    target: *Target,
) !Frame {
    _ = self;
    return try Frame.begin(.{}, renderer, target);
}
