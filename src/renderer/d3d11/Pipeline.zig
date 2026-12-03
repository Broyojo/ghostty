//! A pipeline: vertex and pixel shaders, the vertex input layout, and
//! the blend state.
const Self = @This();

const std = @import("std");
const com = @import("com.zig");

pub const Options = struct {
    device: *com.ID3D11Device,

    /// Compiled shader bytecode.
    vertex_fn: []const u8,
    fragment_fn: []const u8,

    /// Whether the vertex attributes step per vertex or per instance.
    step_fn: StepFunction = .per_vertex,

    /// Premultiplied alpha blending (one, one minus source alpha).
    blending_enabled: bool = true,

    pub const StepFunction = enum {
        constant,
        per_vertex,
        per_instance,
    };
};

vs: *com.ID3D11VertexShader,
ps: *com.ID3D11PixelShader,
layout: ?*com.ID3D11InputLayout,
/// Null for no blending (the default state).
blend: ?*com.ID3D11BlendState,
/// Bytes per vertex (or instance) in the vertex buffer.
stride: usize,

pub fn init(comptime VertexAttributes: ?type, opts: Options) !Self {
    var vs: ?*com.ID3D11VertexShader = null;
    try com.check(opts.device.createVertexShader(opts.vertex_fn.ptr, opts.vertex_fn.len, &vs), "CreateVertexShader");
    errdefer com.IUnknown.release(vs.?);

    var ps: ?*com.ID3D11PixelShader = null;
    try com.check(opts.device.createPixelShader(opts.fragment_fn.ptr, opts.fragment_fn.len, &ps), "CreatePixelShader");
    errdefer com.IUnknown.release(ps.?);

    var layout: ?*com.ID3D11InputLayout = null;
    if (VertexAttributes) |VA| {
        const elements = inputElements(VA, opts.step_fn);
        try com.check(opts.device.createInputLayout(
            &elements,
            elements.len,
            opts.vertex_fn.ptr,
            opts.vertex_fn.len,
            &layout,
        ), "CreateInputLayout");
    }
    errdefer com.release(layout);

    var blend: ?*com.ID3D11BlendState = null;
    if (opts.blending_enabled) {
        var desc: com.BLEND_DESC = .{};
        desc.RenderTarget[0] = .{
            .BlendEnable = 1,
            .SrcBlend = com.BLEND_ONE,
            .DestBlend = com.BLEND_INV_SRC_ALPHA,
            .SrcBlendAlpha = com.BLEND_ONE,
            .DestBlendAlpha = com.BLEND_INV_SRC_ALPHA,
        };
        try com.check(opts.device.createBlendState(&desc, &blend), "CreateBlendState");
    }

    return .{
        .vs = vs.?,
        .ps = ps.?,
        .layout = layout,
        .blend = blend,
        .stride = if (VertexAttributes) |VA| @sizeOf(VA) else 0,
    };
}

pub fn deinit(self: *const Self) void {
    com.release(self.blend);
    com.release(self.layout);
    com.IUnknown.release(self.ps);
    com.IUnknown.release(self.vs);
}

/// The input layout for a vertex struct: field i is TEXCOORDi in the
/// shader, with a format matching its Zig type.
fn inputElements(
    comptime T: type,
    step_fn: Options.StepFunction,
) [@typeInfo(T).@"struct".field_names.len]com.INPUT_ELEMENT_DESC {
    const info = @typeInfo(T).@"struct";
    var elements: [info.field_names.len]com.INPUT_ELEMENT_DESC = undefined;
    inline for (info.field_names, info.field_types, 0..) |name, FT, i| {
        elements[i] = .{
            .SemanticName = "TEXCOORD",
            .SemanticIndex = i,
            .Format = format(FT),
            .InputSlot = 0,
            .AlignedByteOffset = @offsetOf(T, name),
            .InputSlotClass = switch (step_fn) {
                .per_vertex => com.INPUT_PER_VERTEX_DATA,
                .per_instance, .constant => com.INPUT_PER_INSTANCE_DATA,
            },
            .InstanceDataStepRate = switch (step_fn) {
                .per_vertex => 0,
                .per_instance => 1,
                // Every instance reads the first element.
                .constant => std.math.maxInt(u32),
            },
        };
    }
    return elements;
}

fn format(comptime T: type) com.DXGI_FORMAT {
    // Enums and packed structs are their backing integers.
    const Int = switch (@typeInfo(T)) {
        .@"enum" => |e| e.tag_type,
        .@"struct" => |s| s.backing_integer.?,
        else => T,
    };
    return switch (Int) {
        u8 => .r8_uint,
        u32 => .r32_uint,
        f32 => .r32_float,
        [2]u16 => .r16g16_uint,
        [2]i16 => .r16g16_sint,
        [2]u32 => .r32g32_uint,
        [2]f32 => .r32g32_float,
        [4]u8 => .r8g8b8a8_uint,
        [4]f32 => .r32g32b32a32_float,
        else => @compileError("no Direct3D vertex format for " ++ @typeName(T)),
    };
}
