#pragma once
#include <stdbool.h>
#include "private/macros.h"
#include "version.h"

#ifdef __cplusplus
extern "C" {
#endif

typedef struct clap_host {
   clap_version_t clap_version; // initialized to CLAP_VERSION

   void *host_data;

   const char *name;
   const char *vendor;
   const char *url;
   const char *version;

   // Get an extension in the host by id; returns NULL when not provided.
   const void *(CLAP_ABI *get_extension)(const struct clap_host *host, const char *extension_id);

   // Request the host to restart the plugin.
   void(CLAP_ABI *request_restart)(const struct clap_host *host);

   // Request the host to call clap_plugin.process().
   void(CLAP_ABI *request_process)(const struct clap_host *host);

   // Request the host to schedule a call to clap_plugin.on_main_thread().
   void(CLAP_ABI *request_callback)(const struct clap_host *host);
} clap_host_t;

#ifdef __cplusplus
}
#endif
