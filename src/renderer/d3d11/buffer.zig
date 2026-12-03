//! GPU buffers: vertex data (also readable from shaders as Buffer<uint>,
//! e.g. the cell background colors) and the uniforms (a constant buffer).
//! Dynamic buffers, rewritten with Map(WRITE_DISCARD) when they change.
const std = @import("std");
const com = @import("com.zig");

const log = std.log.scoped(.d3d11);

pub const Kind = enum {
    /// A vertex buffer that shaders can also read as Buffer<uint>.
    vertex,
    /// A constant buffer (the uniforms).
    constant,
};

pub const Options = struct {
    device: *com.ID3D11Device,
    context: *com.ID3D11DeviceContext,
    kind: Kind = .vertex,
};

/// What a render pass step binds.
pub const Handle = struct {
    buffer: *com.ID3D11Buffer,
    /// The Buffer<uint> view, for vertex buffers.
    srv: ?*com.ID3D11ShaderResourceView,
};

pub fn Buffer(comptime T: type) type {
    return struct {
        const Self = @This();

        buffer: Handle,
        opts: Options,
        /// Capacity, in elements.
        len: usize,

        pub fn init(opts: Options, len: usize) !Self {
            return .{
                .buffer = try create(opts, len),
                .opts = opts,
                .len = len,
            };
        }

        pub fn initFill(opts: Options, data: []const T) !Self {
            var self = try init(opts, data.len);
            errdefer self.deinit();
            try self.sync(data);
            return self;
        }

        pub fn deinit(self: Self) void {
            destroy(self.buffer);
        }

        /// Replace the contents, growing the buffer if needed.
        pub fn sync(self: *Self, data: []const T) !void {
            try self.ensureCapacity(data.len);
            const dst = try self.map();
            defer self.opts.context.unmap(self.buffer.buffer, 0);
            @memcpy(dst[0 .. data.len * @sizeOf(T)], std.mem.sliceAsBytes(data));
        }

        /// Replace the contents with the lists, one after another.
        /// Returns the number of elements written.
        pub fn syncFromArrayLists(self: *Self, lists: []const std.ArrayList(T)) !usize {
            var total: usize = 0;
            for (lists) |list| total += list.items.len;
            try self.ensureCapacity(total);

            const dst = try self.map();
            defer self.opts.context.unmap(self.buffer.buffer, 0);
            var offset: usize = 0;
            for (lists) |list| {
                const bytes = std.mem.sliceAsBytes(list.items);
                @memcpy(dst[offset..][0..bytes.len], bytes);
                offset += bytes.len;
            }
            return total;
        }

        fn ensureCapacity(self: *Self, len: usize) !void {
            if (len <= self.len) return;
            const new_len = len * 2;
            const handle = try create(self.opts, new_len);
            destroy(self.buffer);
            self.buffer = handle;
            self.len = new_len;
        }

        fn map(self: *Self) ![*]u8 {
            var mapped: com.MAPPED_SUBRESOURCE = .{};
            try com.check(
                self.opts.context.map(self.buffer.buffer, 0, com.MAP_WRITE_DISCARD, 0, &mapped),
                "Map",
            );
            return @ptrCast(mapped.pData.?);
        }

        fn byteSize(opts: Options, len: usize) u32 {
            var size = @max(len, 1) * @sizeOf(T);
            // Constant buffers come in 16-byte registers; Buffer<uint>
            // views in 4-byte elements.
            const unit: usize = if (opts.kind == .constant) 16 else 4;
            size = std.mem.alignForward(usize, size, unit);
            return @intCast(size);
        }

        fn create(opts: Options, len: usize) !Handle {
            const size = byteSize(opts, len);
            const desc: com.BUFFER_DESC = .{
                .ByteWidth = size,
                .Usage = com.USAGE_DYNAMIC,
                .BindFlags = switch (opts.kind) {
                    .vertex => com.BIND_VERTEX_BUFFER | com.BIND_SHADER_RESOURCE,
                    .constant => com.BIND_CONSTANT_BUFFER,
                },
                .CPUAccessFlags = com.CPU_ACCESS_WRITE,
            };
            var buffer: ?*com.ID3D11Buffer = null;
            try com.check(opts.device.createBuffer(&desc, null, &buffer), "CreateBuffer");
            errdefer com.release(buffer);

            var srv: ?*com.ID3D11ShaderResourceView = null;
            if (opts.kind == .vertex) {
                const view: com.SHADER_RESOURCE_VIEW_DESC = .{
                    .Format = .r32_uint,
                    .ViewDimension = com.SRV_DIMENSION_BUFFER,
                    // FirstElement, NumElements
                    .u = .{ 0, size / 4, 0, 0 },
                };
                try com.check(opts.device.createShaderResourceView(buffer.?, &view, &srv), "CreateShaderResourceView(buffer)");
            }

            return .{ .buffer = buffer.?, .srv = srv };
        }

        fn destroy(handle: Handle) void {
            com.release(handle.srv);
            com.IUnknown.release(handle.buffer);
        }
    };
}
