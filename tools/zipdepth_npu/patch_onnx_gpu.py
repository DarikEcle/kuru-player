"""Rewrite the ZipDepth-base-NPU ONNX for the TFLite GPU delegate.

The NPU export has two patterns the TFLite 2.15 GPU delegate rejects with
"The GPU delegate failed to apply: Shapes are not equal":

  1) StripPoolingAttention adds two dynamic strip tensors with different
     shapes, [1,C,H,1] + [1,C,1,W].  TFLite GPU elementwise broadcast only
     accepts a smaller tensor that is <= the larger in both H and W.
     Replace the Add with nearest-neighbour Resize of each strip to H,W
     followed by a same-shape Add (RESIZE_NEAREST_NEIGHBOR is supported by
     the GPU delegate; onnx2tf 1.28.8's Tile/Expand lowerings are not clean).
  2) FastConvexUpsample computes 1 - alpha via a scalar-first Sub.  Replace
     alpha*a + (1-alpha)*b with alpha*a + b + (-1)*(alpha*b), which uses only
     same-shape Add/Mul and a scalar-second Mul.

  3) Grouped Conv2D (group=4 cross-scale projections) makes the TFLite GPU
     delegate emit an internal SPLIT node; the OpenGL backend has no shader
     for SPLIT.  Replace each grouped 1x1 Conv with a plain Conv whose
     weights are the zero-padded block-diagonal expansion (identical output,
     no SPLIT node; depthwise convs stay DEPTHWISE_CONV_2D).

The graph is mathematically identical.  Output is a new ONNX file, keeping
the original export untouched.
"""
import os
import sys
import numpy as np
import onnx
from onnx import TensorProto, helper, numpy_helper

ROOT = os.path.dirname(os.path.abspath(__file__))
SRC = os.path.join(ROOT, "out", "zipdepth_base_npu_288x512_raw.onnx")
DST = os.path.join(ROOT, "out", "zipdepth_base_npu_288x512_gpu.onnx")


def tensor_shape(model, name):
    for vi in list(model.graph.value_info) + list(model.graph.input) + list(model.graph.output):
        if vi.name == name:
            return [d.dim_value for d in vi.type.tensor_type.shape.dim]
    for init in model.graph.initializer:
        if init.name == name:
            return list(init.dims)
    return None


def add_vi(model, name, shape, elem_type=TensorProto.FLOAT):
    model.graph.value_info.append(
        helper.make_tensor_value_info(name, elem_type, shape))


def main():
    model = onnx.load(SRC)
    g = model.graph
    nodes = list(g.node)

    # ---- 1) StripPoolingAttention double broadcast -> two Tiles + Add ----
    add_idx = None
    for i, n in enumerate(nodes):
        if n.op_type == "Add" and "stage2.3/Add" in n.name:
            add_idx = i
            break
    if add_idx is None:
        raise SystemExit("stage2.3 Add node not found")

    add = nodes[add_idx]
    h_name, w_name = add.input[0], add.input[1]
    h_shape = tensor_shape(model, h_name)
    w_shape = tensor_shape(model, w_name)
    out_shape = tensor_shape(model, add.output[0])
    if h_shape is None or w_shape is None or out_shape is None:
        raise SystemExit(f"missing shapes: {h_name} {h_shape}, {w_name} {w_shape}, out {out_shape}")
    print("strip add:", h_name, h_shape, "+", w_name, w_shape, "->", out_shape)

    # [1,C,H,1] -> [1,C,H,W] by replicating along W; [1,C,1,W] -> [1,C,H,W]
    # by replicating along H. Nearest-neighbour with exact integer scales is
    # an exact broadcast.
    h_scales = [1.0, 1.0, 1.0, float(out_shape[3] // h_shape[3])]
    w_scales = [1.0, 1.0, float(out_shape[2] // w_shape[2]), 1.0]
    g.initializer.append(numpy_helper.from_array(np.array(h_scales, dtype=np.float32),
                                                 name="gpu_resize_h_scales"))
    g.initializer.append(numpy_helper.from_array(np.array(w_scales, dtype=np.float32),
                                                 name="gpu_resize_w_scales"))

    th = "/encoder/stage2/stage2.3/gpu_Resize_h_output_0"
    tw = "/encoder/stage2/stage2.3/gpu_Resize_w_output_0"
    resize_h = helper.make_node(
        "Resize", [h_name, "", "gpu_resize_h_scales"], [th],
        name="/encoder/stage2/stage2.3/gpu_Resize_h",
        mode="nearest", coordinate_transformation_mode="asymmetric")
    resize_w = helper.make_node(
        "Resize", [w_name, "", "gpu_resize_w_scales"], [tw],
        name="/encoder/stage2/stage2.3/gpu_Resize_w",
        mode="nearest", coordinate_transformation_mode="asymmetric")
    add_new = helper.make_node("Add", [th, tw], list(add.output),
                               name=add.name)
    nodes[add_idx:add_idx + 1] = [resize_h, resize_w, add_new]
    add_vi(model, th, out_shape)
    add_vi(model, tw, out_shape)

    # ---- 2) 1 - alpha scalar-first Sub -> same-shape blend ----
    by_name = {n.name: n for n in nodes}
    mul_name = "/decoder/convex_up/Mul"
    sub_name = "/decoder/convex_up/Sub"
    mul1_name = "/decoder/convex_up/Mul_1"
    final_add_name = "/decoder/convex_up/Add"
    for req in (mul_name, sub_name, mul1_name, final_add_name):
        if req not in by_name:
            raise SystemExit(f"missing node {req}")

    mul = by_name[mul_name]
    sub = by_name[sub_name]
    mul1 = by_name[mul1_name]
    final_add = by_name[final_add_name]
    # alpha = Sub input 1 (Sub is scalar_const - sigmoid)
    alpha = sub.input[1]
    a = mul.input[1] if mul.input[0] == alpha else mul.input[0]
    b = mul1.input[1] if mul1.input[0] == sub.output[0] else mul1.input[0]
    out_name = final_add.output[0]
    b_shape = tensor_shape(model, b)
    out_shape = tensor_shape(model, out_name)
    print("blend:", "alpha", alpha, "a", a, "b", b, b_shape, "->", out_shape)

    g.initializer.append(numpy_helper.from_array(np.array(-1.0, dtype=np.float32),
                                                 name="gpu_neg_one"))
    sb = "/decoder/convex_up/gpu_sb"
    nsb = "/decoder/convex_up/gpu_neg_sb"
    main_sum = "/decoder/convex_up/gpu_main_sum"
    new_nodes = [
        helper.make_node("Mul", [alpha, b], [sb],
                         name="/decoder/convex_up/gpu_Mul_sb"),
        helper.make_node("Mul", [sb, "gpu_neg_one"], [nsb],
                         name="/decoder/convex_up/gpu_Neg_sb"),
        helper.make_node("Add", list(mul.output) + [b], [main_sum],
                         name="/decoder/convex_up/gpu_Add_main"),
        helper.make_node("Add", [main_sum, nsb], [out_name],
                         name=final_add.name),
    ]
    add_vi(model, sb, b_shape)
    add_vi(model, nsb, b_shape)
    add_vi(model, main_sum, out_shape)

    # Replace [Sub, Mul_1, Add] with the four nodes; keep the original Mul.
    start = next(i for i, n in enumerate(nodes) if n.name == sub_name)
    end = next(i for i, n in enumerate(nodes) if n.name == final_add_name)
    if not (nodes[start].name == sub_name and nodes[end].name == final_add_name):
        raise SystemExit("unexpected blend node order")
    nodes[start:end + 1] = new_nodes

    # ---- 3) grouped 1x1/3x3 Conv -> dense block-diagonal Conv ----
    # TFLite GPU OpenGL lacks the SPLIT shader that the delegate uses to
    # resolve grouped Conv2D; depthwise (in_per_group==1) already becomes
    # DEPTHWISE_CONV_2D, but groups=4 cross-scale projections must become
    # plain grouped-free Conv2D with zero-padded block-diagonal weights.
    inits = {i.name: i for i in g.initializer}
    converted = 0
    for node in nodes:
        if node.op_type != "Conv":
            continue
        group = 1
        for attr in node.attribute:
            if attr.name == "group":
                group = attr.i
        if group <= 1:
            continue
        w_init = inits.get(node.input[1])
        if w_init is None:
            continue
        w = numpy_helper.to_array(w_init)
        if w.ndim != 4:
            continue
        out_c, in_pg, kh, kw = w.shape
        if in_pg == 1:
            continue  # depthwise: TFLite maps it to DEPTHWISE_CONV_2D
        cin = in_pg * group
        if out_c % group != 0:
            raise SystemExit(f"grouped conv {node.name}: out {out_c} not divisible by {group}")
        oc = out_c // group
        dense = np.zeros((out_c, cin, kh, kw), dtype=w.dtype)
        for gi in range(group):
            dense[gi * oc:(gi + 1) * oc, gi * in_pg:(gi + 1) * in_pg, :, :] = \
                w[gi * oc:(gi + 1) * oc]
        new_name = node.input[1] + "_dense"
        g.initializer.append(numpy_helper.from_array(dense, new_name))
        node.input[1] = new_name
        for attr in node.attribute:
            if attr.name == "group":
                attr.i = 1
        converted += 1
    print("dense-converted grouped convs:", converted)

    del g.node[:]
    g.node.extend(nodes)

    onnx.checker.check_model(model)
    onnx.save(model, DST)
    print("saved", DST, os.path.getsize(DST), "bytes")
    print("ops:", sorted({n.op_type for n in g.node}))
    # sanity: no StripPooling-style two-dynamic-input broadcast left
    for n in g.node:
        if n.op_type in ("Add", "Sub", "Mul") and len(n.input) == 2:
            sa = tensor_shape(model, n.input[0])
            sb = tensor_shape(model, n.input[1])
            if sa and sb and sa != sb and sa[2] > 1 and sb[2] > 1 and sa[3] > 1 and sb[3] > 1:
                print("broadcast left:", n.op_type, n.name, sa, sb)


if __name__ == "__main__":
    main()
