#pragma once
#include <stdbool.h>
#include <stdint.h>
#include "../host.h"
#include "../id.h"
#include "../plugin.h"
#include "../private/macros.h"
#include "../string-sizes.h"

#ifdef __cplusplus
extern "C" {
#endif

#define CLAP_EXT_AUDIO_PORTS "clap.audio-ports"

#define CLAP_PORT_MONO "mono"
#define CLAP_PORT_STEREO "stereo"

typedef struct clap_audio_port_info {
   clap_id id;
   char name[CLAP_NAME_SIZE];
   uint32_t flags;
   uint32_t channel_count;
   const char *port_type;
   clap_id in_place_pair;
} clap_audio_port_info_t;

typedef struct clap_plugin_audio_ports {
   uint32_t(CLAP_ABI *count)(const clap_plugin_t *plugin, bool is_input);
   bool(CLAP_ABI *get)(const clap_plugin_t *plugin,
                       uint32_t index,
                       bool is_input,
                       clap_audio_port_info_t *info);
} clap_plugin_audio_ports_t;

typedef struct clap_host_audio_ports {
   bool(CLAP_ABI *is_rescan_flag_supported)(const clap_host_t *host, uint32_t flag);
   void(CLAP_ABI *rescan)(const clap_host_t *host, uint32_t flags);
} clap_host_audio_ports_t;

#ifdef __cplusplus
}
#endif
