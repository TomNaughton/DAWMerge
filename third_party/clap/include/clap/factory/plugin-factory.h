#pragma once
#include <stdint.h>
#include "../private/macros.h"
#include "../host.h"
#include "../plugin.h"

#ifdef __cplusplus
extern "C" {
#endif

#define CLAP_PLUGIN_FACTORY_ID "clap.plugin-factory"

typedef struct clap_plugin_factory {
   // Get the number of plugins available.
   uint32_t(CLAP_ABI *get_plugin_count)(const struct clap_plugin_factory *factory);

   // Retrieves a plugin descriptor by its index; returns NULL in error case.
   const clap_plugin_descriptor_t *(CLAP_ABI *get_plugin_descriptor)(const struct clap_plugin_factory *factory,
                                                                     uint32_t index);

   // Create a clap_plugin by its plugin_id. The returned pointer must be freed with
   // clap_plugin.destroy(); the plugin is in an inactive state.
   const clap_plugin_t *(CLAP_ABI *create_plugin)(const struct clap_plugin_factory *factory,
                                                  const clap_host_t *host,
                                                  const char *plugin_id);
} clap_plugin_factory_t;

#ifdef __cplusplus
}
#endif
