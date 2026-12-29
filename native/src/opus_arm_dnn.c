/* The table libopus picks its neural network's linear layer from at run time on 32-bit ARM. dnn/arm/dnn_arm.h of 1.6.1
 * uses it in every build that looks for NEON at run time, and dnn/arm/arm_dnn_map.c defines it only in those that also
 * look for the dot product instructions. */
#include "arm/armcpu.h"
#include "nnet.h"

void (*const DNN_COMPUTE_LINEAR_IMPL[OPUS_ARCHMASK + 1])(const LinearLayer *linear, float *out, const float *in) = {
    compute_linear_c, compute_linear_c, compute_linear_c, MAY_HAVE_NEON(compute_linear), MAY_HAVE_NEON(compute_linear)};
