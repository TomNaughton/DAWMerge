#pragma once
#include <stdbool.h>
#include "version.h"
#include "private/macros.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct clap_plugin_entry {
   clap_version_t clap_version; // initialized to CLAP_VERSION
   bool(CLAP_ABI *init)(const char *plugin_path);
   void(CLAP_ABI *deinit)(void);
   const void *(CLAP_ABI *get_factory)(const char *factory_id);
} clap_plugin_entry_t;

// The plugin entry point, exported by every CLAP plugin in one translation unit.
CLAP_EXPORT extern const clap_plugin_entry_t clap_entry;

#ifdef __cplusplus
}
#endif
