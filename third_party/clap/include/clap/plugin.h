#pragma once
#include <stdbool.h>
#include <stdint.h>
#include "private/macros.h"
#include "process.h"
#include "version.h"

#ifdef __cplusplus
extern "C" {
#endif

// Plugin feature tags (see clap/plugin-features.h upstream).
#define CLAP_PLUGIN_FEATURE_INSTRUMENT "instrument"
#define CLAP_PLUGIN_FEATURE_AUDIO_EFFECT "audio-effect"
#define CLAP_PLUGIN_FEATURE_NOTE_EFFECT "note-effect"
#define CLAP_PLUGIN_FEATURE_ANALYZER "analyzer"
#define CLAP_PLUGIN_FEATURE_STEREO "stereo"
#define CLAP_PLUGIN_FEATURE_SURROUND "surround"
#define CLAP_PLUGIN_FEATURE_MONO "mono"

typedef struct clap_plugin_descriptor {
   clap_version_t clap_version; // initialized to CLAP_VERSION

   const char *id;          // e.g. "com.dawmerge.clap-test-plugin"
   const char *name;        // e.g. "Dawmerge CLAP Test Plugin"
   const char *vendor;      // e.g. "dawmerge"
   const char *url;         // e.g. "https://example.invalid/"
   const char *manual_url;  // e.g. "https://example.invalid/manual"
   const char *support_url; // e.g. "https://example.invalid/support"
   const char *version;     // e.g. "1.0.0"
   const char *description; // e.g. "Synthetic stereo effect"

   // NULL terminated list of keywords.
   const char *const *features;
} clap_plugin_descriptor_t;

#define CLAP_PLUGIN_DESCRIPTOR_INIT(id, name, vendor, url, manual_url, support_url, version, description, features) \
   {CLAP_VERSION_INIT, id, name, vendor, url, manual_url, support_url, version, description, features}

typedef struct clap_plugin {
   // The plugin descriptor; must not be freed by the host.
   const clap_plugin_descriptor_t *desc;

   // Pointer to the plugin's data.
   void *plugin_data;

   // Initialize the plugin after creation; returns true on success.
   bool(CLAP_ABI *init)(const struct clap_plugin *plugin);

   // Destroy the plugin; it must be the last function called.
   void(CLAP_ABI *destroy)(const struct clap_plugin *plugin);

   // Activate the plugin; returns true on success.
   bool(CLAP_ABI *activate)(const struct clap_plugin *plugin,
                            double sample_rate,
                            uint32_t min_frames_count,
                            uint32_t max_frames_count);

   // Deactivate the plugin.
   void(CLAP_ABI *deactivate)(const struct clap_plugin *plugin);

   // Start processing; returns true on success.
   bool(CLAP_ABI *start_processing)(const struct clap_plugin *plugin);

   // Stop processing.
   void(CLAP_ABI *stop_processing)(const struct clap_plugin *plugin);

   // Reset the plugin state.
   void(CLAP_ABI *reset)(const struct clap_plugin *plugin);

   // Process audio and events.
   clap_process_status(CLAP_ABI *process)(const struct clap_plugin *plugin, const clap_process_t *process);

   // Get an extension by id; returns NULL when not provided.
   const void *(CLAP_ABI *get_extension)(const struct clap_plugin *plugin, const char *id);

   // Called on the main thread at a regular interval.
   void(CLAP_ABI *on_main_thread)(const struct clap_plugin *plugin);
} clap_plugin_t;

#ifdef __cplusplus
}
#endif
