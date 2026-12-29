/*
 * Writes the weights of libopus's neural features to the file named on the command line, in the format
 * OPUS_SET_DNN_BLOB reads: one record per array, a 64-byte header (WeightHead) and the data padded to 64
 * bytes. libopus's own write_lpcnet_weights.c leaves out the bandwidth extension, without which a decoder
 * built with it refuses the whole file.
 */
#include <stdio.h>
#include <string.h>

#include "arch.h"
#include "nnet.h"
#include "os_support.h"

#include "pitchdnn_data.c"
#include "fargan_data.c"
#include "plc_data.c"
#include "dred_rdovae_enc_data.c"
#include "dred_rdovae_dec_data.c"
#include "lace_data.c"
#include "nolace_data.c"
#include "bbwenet_data.c"

static int write_weights(const WeightArray *arrays, FILE *file)
{
    static const unsigned char zeros[WEIGHT_BLOCK_SIZE] = {0};
    for (; arrays->name != NULL; arrays++) {
        WeightHead head;
        size_t padding;
        if (strlen(arrays->name) >= sizeof(head.name)) {
            fprintf(stderr, "The name %s is too long.\n", arrays->name);
            return 1;
        }

        memset(&head, 0, sizeof(head));
        memcpy(head.head, "DNNw", 4);
        head.version = WEIGHT_BLOB_VERSION;
        head.type = arrays->type;
        head.size = arrays->size;
        head.block_size = (arrays->size + WEIGHT_BLOCK_SIZE - 1) / WEIGHT_BLOCK_SIZE * WEIGHT_BLOCK_SIZE;
        strcpy(head.name, arrays->name);
        padding = (size_t)(head.block_size - head.size);
        if (sizeof(head) != WEIGHT_BLOCK_SIZE
            || fwrite(&head, 1, sizeof(head), file) != sizeof(head)
            || fwrite(arrays->data, 1, (size_t)head.size, file) != (size_t)head.size
            || fwrite(zeros, 1, padding, file) != padding) {
            fprintf(stderr, "Could not write %s.\n", arrays->name);
            return 1;
        }
    }

    return 0;
}

int main(int argc, char **argv)
{
    static const WeightArray *const models[] = {
        pitchdnn_arrays, fargan_arrays, plcmodel_arrays, rdovaeenc_arrays, rdovaedec_arrays,
        lacelayers_arrays, nolacelayers_arrays, bbwenetlayers_arrays,
    };
    FILE *file;
    size_t i;
    int failed = 0;
    if (argc != 2) {
        fprintf(stderr, "Usage: opus-weights <file>\n");
        return 2;
    }

    file = fopen(argv[1], "wb");
    if (file == NULL) {
        fprintf(stderr, "Could not open %s.\n", argv[1]);
        return 1;
    }

    for (i = 0; i < sizeof(models) / sizeof(models[0]); i++) {
        failed |= write_weights(models[i], file);
    }

    failed |= fclose(file) != 0;
    return failed;
}
