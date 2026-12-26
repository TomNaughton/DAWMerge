#pragma once
#include <stdint.h>
#include "private/macros.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct clap_ostream {
   void *ctx; // context
   int64_t(CLAP_ABI *write)(const struct clap_ostream *stream, const void *buffer, uint64_t size);
} clap_ostream_t;

#ifdef __cplusplus
}
#endif
