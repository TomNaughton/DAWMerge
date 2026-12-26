#pragma once
#include <stdbool.h>
#include "../host.h"
#include "../istream.h"
#include "../ostream.h"
#include "../plugin.h"
#include "../private/macros.h"

#ifdef __cplusplus
extern "C" {
#endif

#define CLAP_EXT_STATE "clap.state"

typedef struct clap_plugin_state {
   // Saves the plugin state into stream; returns true on success.
   bool(CLAP_ABI *save)(const clap_plugin_t *plugin, const clap_ostream_t *stream);

   // Loads the plugin state from stream; returns true on success.
   bool(CLAP_ABI *load)(const clap_plugin_t *plugin, const clap_istream_t *stream);
} clap_plugin_state_t;

typedef struct clap_host_state {
   // Request the host to mark the plugin state as dirty.
   void(CLAP_ABI *mark_dirty)(const clap_host_t *host);
} clap_host_state_t;

#ifdef __cplusplus
}
#endif
