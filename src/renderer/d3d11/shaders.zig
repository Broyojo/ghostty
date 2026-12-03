//! The Direct3D 11 renderer's pipelines (shaders.hlsl) and the data the
//! shaders read: the same layouts as the OpenGL renderer's.
//!
//! The HLSL is compiled at runtime by Windows' own compiler
//! (d3dcompiler_47.dll, part of Windows 10 and later), once per process:
//! every surface's pipelines share the bytecode.
const std = @import("std");
const Allocator = std.mem.Allocator;
const com = @import("com.zig");
const global = @import("../../global.zig");
const Pipeline = @import("Pipeline.zig");

const log = std.log.scoped(.d3d11);

const source = @embedFile("../shaders/shaders.hlsl");

/// Each entry point in shaders.hlsl, compiled on first use.
const Entry = enum {
    full_screen_vs,
    bg_color_ps,
    cell_bg_ps,
    cell_text_vs,
    cell_text_ps,
    image_vs,
    image_ps,
    bg_image_vs,
    bg_image_ps,

    fn target(self: Entry) [:0]const u8 {
        return if (std.mem.endsWith(u8, @tagName(self), "_vs")) "vs_4_0" else "ps_4_0";
    }
};

var compiled: std.EnumArray(Entry, ?[]const u8) = .initFill(null);
var compile_mutex: std.Io.Mutex = .init;

/// The bytecode for one of our entry points, compiled on first use and
/// kept for the life of the process.
fn bytecode(entry: Entry) ![]const u8 {
    compile_mutex.lockUncancelable(global.io());
    defer compile_mutex.unlock(global.io());
    if (compiled.get(entry)) |code| return code;

    const code = try compile(std.heap.page_allocator, source, "shaders.hlsl", @tagName(entry), entry.target());
    compiled.set(entry, code);
    return code;
}

/// Compile HLSL with Windows' compiler. The caller owns the bytecode.
fn compile(
    alloc: Allocator,
    hlsl: []const u8,
    name: [:0]const u8,
    entry: [:0]const u8,
    target: [:0]const u8,
) ![]const u8 {
    const d3dcompile = com.loadD3DCompile() orelse {
        log.err("d3dcompiler_47.dll is missing; can't compile shaders", .{});
        return error.NoShaderCompiler;
    };

    const D3DCOMPILE_OPTIMIZATION_LEVEL3 = 1 << 15;
    var code: ?*com.ID3DBlob = null;
    var errors: ?*com.ID3DBlob = null;
    const hr = d3dcompile(
        hlsl.ptr,
        hlsl.len,
        name,
        null,
        null,
        entry,
        target,
        D3DCOMPILE_OPTIMIZATION_LEVEL3,
        0,
        &code,
        &errors,
    );
    defer com.release(errors);
    defer com.release(code);
    if (hr < 0 or code == null) {
        const message = if (errors) |e| e.bytes() else "";
        log.err("compiling {s} ({s}) failed hr=0x{x:0>8}: {s}", .{ name, entry, @as(u32, @bitCast(hr)), message });
        return error.ShaderCompileFailed;
    }
    return try alloc.dupe(u8, code.?.bytes());
}

pub const PipelineCollection = struct {
    bg_color: Pipeline,
    cell_bg: Pipeline,
    cell_text: Pipeline,
    image: Pipeline,
    bg_image: Pipeline,
};

pub const Shaders = struct {
    pipelines: PipelineCollection,
    /// Custom shaders, in order.
    post_pipelines: []const Pipeline = &.{},
    defunct: bool = false,

    pub const uninit: Shaders = .{
        .pipelines = undefined,
        .defunct = true,
    };

    pub fn init(
        alloc: Allocator,
        device: *com.ID3D11Device,
        post_shaders: []const [:0]const u8,
    ) !Shaders {
        const bg_color = try pipeline(device, null, .full_screen_vs, .bg_color_ps, .per_vertex, false);
        errdefer bg_color.deinit();
        const cell_bg = try pipeline(device, null, .full_screen_vs, .cell_bg_ps, .per_vertex, true);
        errdefer cell_bg.deinit();
        const cell_text = try pipeline(device, CellText, .cell_text_vs, .cell_text_ps, .per_instance, true);
        errdefer cell_text.deinit();
        const image = try pipeline(device, Image, .image_vs, .image_ps, .per_instance, true);
        errdefer image.deinit();
        const bg_image = try pipeline(device, BgImage, .bg_image_vs, .bg_image_ps, .per_instance, true);
        errdefer bg_image.deinit();

        const post_pipelines = initPostPipelines(alloc, device, post_shaders) catch |err| err: {
            log.warn("error initializing custom shaders err={}", .{err});
            break :err &.{};
        };

        return .{
            .pipelines = .{
                .bg_color = bg_color,
                .cell_bg = cell_bg,
                .cell_text = cell_text,
                .image = image,
                .bg_image = bg_image,
            },
            .post_pipelines = post_pipelines,
        };
    }

    pub fn deinit(self: *Shaders, alloc: Allocator) void {
        if (self.defunct) return;
        self.defunct = true;
        inline for (@typeInfo(PipelineCollection).@"struct".field_names) |name| {
            @field(self.pipelines, name).deinit();
        }
        for (self.post_pipelines) |p| p.deinit();
        if (self.post_pipelines.len > 0) alloc.free(self.post_pipelines);
    }
};

/// Custom shaders: HLSL from SPIRV-Cross (see shadertoy.zig), shader
/// model 5.0, so they need a Direct3D 11-class device.
fn initPostPipelines(
    alloc: Allocator,
    device: *com.ID3D11Device,
    sources: []const [:0]const u8,
) ![]const Pipeline {
    if (sources.len == 0) return &.{};
    if (device.getFeatureLevel() < com.FEATURE_LEVEL_11_0) {
        log.warn("custom shaders need a Direct3D 11 GPU (feature level 11.0); ignoring them", .{});
        return &.{};
    }

    var pipelines: std.ArrayList(Pipeline) = .empty;
    errdefer {
        for (pipelines.items) |p| p.deinit();
        pipelines.deinit(alloc);
    }
    for (sources) |hlsl| {
        const code = try compile(alloc, hlsl, "custom-shader", "main", "ps_5_0");
        defer alloc.free(code);
        try pipelines.append(alloc, try .init(null, .{
            .device = device,
            .vertex_fn = try bytecode(.full_screen_vs),
            .fragment_fn = code,
            .blending_enabled = false,
        }));
    }
    return try pipelines.toOwnedSlice(alloc);
}

fn pipeline(
    device: *com.ID3D11Device,
    comptime VertexAttributes: ?type,
    vertex: Entry,
    fragment: Entry,
    step_fn: Pipeline.Options.StepFunction,
    blending_enabled: bool,
) !Pipeline {
    return try .init(VertexAttributes, .{
        .device = device,
        .vertex_fn = try bytecode(vertex),
        .fragment_fn = try bytecode(fragment),
        .step_fn = step_fn,
        .blending_enabled = blending_enabled,
    });
}

// -----------------------------------------------------------------------
// The data the shaders read. Same layouts as the OpenGL renderer's (see
// opengl/shaders.zig for what each field means); Uniforms also matches
// HLSL constant buffer packing (shaders.hlsl's Globals).

pub const Uniforms = extern struct {
    projection_matrix: [4][4]f32 align(16),
    screen_size: [2]f32 align(8),
    cell_size: [2]f32 align(8),
    grid_size: [2]u16 align(4),
    grid_padding: [4]f32 align(16),
    padding_extend: PaddingExtend align(4),
    min_contrast: f32 align(4),
    cursor_pos: [2]u16 align(4),
    cursor_color: [4]u8 align(4),
    bg_color: [4]u8 align(4),
    bools: Bools align(4),

    const Bools = packed struct(u32) {
        cursor_wide: bool,
        use_display_p3: bool,
        use_linear_blending: bool,
        use_linear_correction: bool = false,
        _padding: u28 = 0,
    };

    const PaddingExtend = packed struct(u32) {
        left: bool = false,
        right: bool = false,
        up: bool = false,
        down: bool = false,
        _padding: u28 = 0,
    };
};

pub const CellText = extern struct {
    glyph_pos: [2]u32 align(8) = .{ 0, 0 },
    glyph_size: [2]u32 align(8) = .{ 0, 0 },
    bearings: [2]i16 align(4) = .{ 0, 0 },
    grid_pos: [2]u16 align(4),
    color: [4]u8 align(4),
    atlas: Atlas align(1),
    bools: packed struct(u8) {
        no_min_contrast: bool = false,
        is_cursor_glyph: bool = false,
        _padding: u6 = 0,
    } align(1) = .{},

    pub const Atlas = enum(u8) {
        grayscale = 0,
        color = 1,
    };
};

pub const CellBg = [4]u8;

pub const Image = extern struct {
    grid_pos: [2]f32 align(8),
    cell_offset: [2]f32 align(8),
    source_rect: [4]f32 align(16),
    dest_size: [2]f32 align(8),
};

pub const BgImage = extern struct {
    opacity: f32 align(4),
    info: Info align(1),

    pub const Info = packed struct(u8) {
        position: Position,
        fit: Fit,
        repeat: bool,
        _padding: u1 = 0,

        pub const Position = enum(u4) {
            tl = 0,
            tc = 1,
            tr = 2,
            ml = 3,
            mc = 4,
            mr = 5,
            bl = 6,
            bc = 7,
            br = 8,
        };

        pub const Fit = enum(u2) {
            contain = 0,
            cover = 1,
            stretch = 2,
            none = 3,
        };
    };
};
