#pragma once
#include <stdbool.h>
#include <stdint.h>
#include "private/macros.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct clap_version {
   uint32_t major;
   uint32_t minor;
   uint32_t revision;
} clap_version_t;

#define CLAP_VERSION_MAJOR 1
#define CLAP_VERSION_MINOR 2
#define CLAP_VERSION_REVISION 6

#define CLAP_VERSION_INIT {CLAP_VERSION_MAJOR, CLAP_VERSION_MINOR, CLAP_VERSION_REVISION}

static const clap_version_t CLAP_VERSION = CLAP_VERSION_INIT;

// Versions 1.x.x and later are compatible; 0.x.x plugins are not supported.
CLAP_NODISCARD static inline bool clap_version_is_compatible(const clap_version_t v) {
   return v.major >= 1;
}

#ifdef __cplusplus
}
#endif
