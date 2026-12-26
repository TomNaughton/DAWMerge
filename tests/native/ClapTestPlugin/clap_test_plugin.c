// Synthetic CLAP test plugin for dawmerge.
//
// A stereo effect with three parameters (gain, stepped tone, hidden) and an opaque 32-bit
// `residue` kept only in the state blob. No third-party code beyond the vendored CLAP headers
// (MIT, third_party/clap). The plugin exports `dawmerge_abi_layout` so ClapAbiLayoutTests can
// compare the C ABI layout with the managed ClapAbi mirror.

#include <stddef.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "clap/clap.h"

#define TEST_PLUGIN_ID "com.dawmerge.clap-test-plugin"
#define TEST_STATE_MAGIC 0x4D574144u /* bytes "DAWM" when written little-endian */
#define TEST_STATE_VERSION 1u
#define TEST_STATE_BYTES 36u
#define TEST_DEFAULT_RESIDUE 0x5EEDu
#define TEST_PARAM_COUNT 3u

enum { PARAM_GAIN = 0, PARAM_TONE = 1, PARAM_HIDDEN = 2 };

typedef struct test_param {
   clap_id id;
   const char *name;
   double min_value;
   double max_value;
   double default_value;
   uint32_t flags;
   double value;
} test_param_t;

typedef struct test_plugin {
   clap_plugin_t plugin;
   const clap_host_t *host;
   test_param_t params[TEST_PARAM_COUNT];
   double sample_rate;
   double filter_state_l;
   double filter_state_r;
   uint32_t residue;
} test_plugin_t;

// ---------------------------------------------------------------------------------------------
// Little-endian state blob: magic u32, version u32, gain f64, tone f64, hidden f64, residue u32.
// ---------------------------------------------------------------------------------------------

static void write_u32_le(unsigned char *p, uint32_t value) {
   p[0] = (unsigned char)(value & 0xFFu);
   p[1] = (unsigned char)((value >> 8) & 0xFFu);
   p[2] = (unsigned char)((value >> 16) & 0xFFu);
   p[3] = (unsigned char)((value >> 24) & 0xFFu);
}

static uint32_t read_u32_le(const unsigned char *p) {
   return (uint32_t)p[0] | ((uint32_t)p[1] << 8) | ((uint32_t)p[2] << 16) | ((uint32_t)p[3] << 24);
}

static void write_f64_le(unsigned char *p, double value) {
   uint64_t bits = 0;
   memcpy(&bits, &value, sizeof(bits));
   for (int i = 0; i < 8; i++) {
      p[i] = (unsigned char)((bits >> (8 * i)) & 0xFFu);
   }
}

static double read_f64_le(const unsigned char *p) {
   uint64_t bits = 0;
   for (int i = 0; i < 8; i++) {
      bits |= ((uint64_t)p[i]) << (8 * i);
   }
   double value = 0.0;
   memcpy(&value, &bits, sizeof(value));
   return value;
}

// ---------------------------------------------------------------------------------------------
// Parameters
// ---------------------------------------------------------------------------------------------

static void init_params(test_plugin_t *self) {
   self->params[PARAM_GAIN] = (test_param_t){
       .id = 0,
       .name = "gain",
       .min_value = 0.0,
       .max_value = 1.0,
       .default_value = 0.5,
       .flags = 0,
       .value = 0.5,
   };
   self->params[PARAM_TONE] = (test_param_t){
       .id = 1,
       .name = "tone",
       .min_value = 0.0,
       .max_value = 3.0,
       .default_value = 0.0,
       .flags = CLAP_PARAM_IS_STEPPED,
       .value = 0.0,
   };
   self->params[PARAM_HIDDEN] = (test_param_t){
       .id = 2,
       .name = "hidden",
       .min_value = 0.0,
       .max_value = 1.0,
       .default_value = 0.0,
       .flags = CLAP_PARAM_IS_HIDDEN,
       .value = 0.0,
   };
   self->residue = TEST_DEFAULT_RESIDUE;
}

static void tone_to_text(double value, char *display, uint32_t capacity) {
   static const char *names[4] = {"Sine", "Triangle", "Saw", "Square"};
   int index = (int)(value + 0.5);
   if (index < 0) {
      index = 0;
   }
   if (index > 3) {
      index = 3;
   }
   snprintf(display, (size_t)capacity, "%s", names[index]);
}

// ---------------------------------------------------------------------------------------------
// clap.state
// ---------------------------------------------------------------------------------------------

static bool CLAP_ABI state_save(const clap_plugin_t *plugin, const clap_ostream_t *stream) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   unsigned char blob[TEST_STATE_BYTES];
   write_u32_le(blob + 0, TEST_STATE_MAGIC);
   write_u32_le(blob + 4, TEST_STATE_VERSION);
   write_f64_le(blob + 8, self->params[PARAM_GAIN].value);
   write_f64_le(blob + 16, self->params[PARAM_TONE].value);
   write_f64_le(blob + 24, self->params[PARAM_HIDDEN].value);
   write_u32_le(blob + 32, self->residue);
   if (!stream || !stream->write) {
      return false;
   }
   return stream->write(stream, blob, (uint64_t)TEST_STATE_BYTES) == (int64_t)TEST_STATE_BYTES;
}

static bool CLAP_ABI state_load(const clap_plugin_t *plugin, const clap_istream_t *stream) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   if (!stream || !stream->read) {
      return false;
   }
   unsigned char blob[TEST_STATE_BYTES];
   uint64_t total = 0;
   while (total < TEST_STATE_BYTES) {
      int64_t got = stream->read(stream, blob + total, (uint64_t)(TEST_STATE_BYTES - total));
      if (got <= 0) {
         return false;
      }
      total += (uint64_t)got;
   }
   // The state is fixed-size; trailing bytes mean this is not our state blob.
   unsigned char trailing = 0;
   if (stream->read(stream, &trailing, 1) != 0) {
      return false;
   }
   if (read_u32_le(blob) != TEST_STATE_MAGIC || read_u32_le(blob + 4) != TEST_STATE_VERSION) {
      return false;
   }
   self->params[PARAM_GAIN].value = read_f64_le(blob + 8);
   self->params[PARAM_TONE].value = read_f64_le(blob + 16);
   self->params[PARAM_HIDDEN].value = read_f64_le(blob + 24);
   self->residue = read_u32_le(blob + 32);
   return true;
}

static const clap_plugin_state_t plugin_state_ext = {
    .save = state_save,
    .load = state_load,
};

// ---------------------------------------------------------------------------------------------
// clap.params
// ---------------------------------------------------------------------------------------------

static uint32_t CLAP_ABI params_count(const clap_plugin_t *plugin) {
   (void)plugin;
   return TEST_PARAM_COUNT;
}

static bool CLAP_ABI params_get_info(const clap_plugin_t *plugin, uint32_t index, clap_param_info_t *info) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   if (!info || index >= TEST_PARAM_COUNT) {
      return false;
   }
   const test_param_t *param = &self->params[index];
   memset(info, 0, sizeof(*info));
   info->id = param->id;
   info->flags = param->flags;
   info->cookie = (void *)param;
   snprintf(info->name, sizeof(info->name), "%s", param->name);
   info->module[0] = '\0';
   info->min_value = param->min_value;
   info->max_value = param->max_value;
   info->default_value = param->default_value;
   return true;
}

static bool CLAP_ABI params_get_value(const clap_plugin_t *plugin, clap_id param_id, double *value) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   if (!value || param_id >= TEST_PARAM_COUNT) {
      return false;
   }
   *value = self->params[param_id].value;
   return true;
}

static bool CLAP_ABI params_value_to_text(const clap_plugin_t *plugin,
                                          clap_id param_id,
                                          double value,
                                          char *display,
                                          uint32_t display_capacity) {
   (void)plugin;
   if (!display || display_capacity == 0) {
      return false;
   }
   switch (param_id) {
   case PARAM_GAIN:
      snprintf(display, (size_t)display_capacity, "%.2f", value);
      return true;
   case PARAM_TONE:
      tone_to_text(value, display, display_capacity);
      return true;
   case PARAM_HIDDEN:
      snprintf(display, (size_t)display_capacity, "%s", value >= 0.5 ? "on" : "off");
      return true;
   default:
      display[0] = '\0';
      return false;
   }
}

static bool CLAP_ABI params_text_to_value(const clap_plugin_t *plugin,
                                          clap_id param_id,
                                          const char *display,
                                          double *value) {
   (void)plugin;
   if (!display || !value || param_id >= TEST_PARAM_COUNT) {
      return false;
   }
   char *end = NULL;
   double parsed = strtod(display, &end);
   if (end == display || *end != '\0') {
      return false;
   }
   if (parsed < 0.0) {
      parsed = 0.0;
   }
   if (parsed > 3.0) {
      parsed = 3.0;
   }
   if (param_id == PARAM_TONE) {
      parsed = (double)(int)parsed;
   } else if (parsed > 1.0) {
      parsed = 1.0;
   }
   *value = parsed;
   return true;
}

static void CLAP_ABI params_flush(const clap_plugin_t *plugin,
                                  const clap_input_events_t *in,
                                  const clap_output_events_t *out) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   (void)out;
   if (!in || !in->size || !in->get) {
      return;
   }
   uint32_t count = in->size(in);
   for (uint32_t i = 0; i < count; i++) {
      const clap_event_header_t *header = in->get(in, i);
      if (!header || header->space_id != CLAP_CORE_EVENT_SPACE_ID
          || header->type != CLAP_EVENT_PARAM_VALUE || header->size < sizeof(clap_event_param_value_t)) {
         continue;
      }
      const clap_event_param_value_t *event = (const clap_event_param_value_t *)header;
      if (event->param_id >= TEST_PARAM_COUNT) {
         continue;
      }
      test_param_t *param = &self->params[event->param_id];
      double value = event->value;
      if (value < param->min_value) {
         value = param->min_value;
      }
      if (value > param->max_value) {
         value = param->max_value;
      }
      if (param->id == PARAM_TONE) {
         value = (double)(int)value; /* stepped: integer values only */
      }
      param->value = value;
   }
}

static const clap_plugin_params_t plugin_params_ext = {
    .count = params_count,
    .get_info = params_get_info,
    .get_value = params_get_value,
    .value_to_text = params_value_to_text,
    .text_to_value = params_text_to_value,
    .flush = params_flush,
};

// ---------------------------------------------------------------------------------------------
// clap.audio-ports: one stereo input and one stereo output port so the render probe can drive
// the process callback (activate / process / deactivate).
// ---------------------------------------------------------------------------------------------

static uint32_t CLAP_ABI audio_ports_count(const clap_plugin_t *plugin, bool is_input) {
   (void)plugin;
   (void)is_input;
   return 1;
}

static bool CLAP_ABI audio_ports_get(const clap_plugin_t *plugin,
                                     uint32_t index,
                                     bool is_input,
                                     clap_audio_port_info_t *info) {
   (void)plugin;
   (void)is_input;
   if (!info || index != 0) {
      return false;
   }
   memset(info, 0, sizeof(*info));
   info->id = 0;
   snprintf(info->name, sizeof(info->name), "%s", "main");
   info->flags = CLAP_AUDIO_PORT_IS_MAIN;
   info->channel_count = 2;
   info->port_type = CLAP_PORT_STEREO;
   info->in_place_pair = CLAP_INVALID_ID;
   return true;
}

static const clap_plugin_audio_ports_t plugin_audio_ports_ext = {
    .count = audio_ports_count,
    .get = audio_ports_get,
};

// ---------------------------------------------------------------------------------------------
// clap_plugin callbacks
// ---------------------------------------------------------------------------------------------

static bool CLAP_ABI plugin_init(const clap_plugin_t *plugin) {
   (void)plugin;
   return true;
}

static void CLAP_ABI plugin_destroy(const clap_plugin_t *plugin) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   self->host = NULL;
   free(self);
}

static bool CLAP_ABI plugin_activate(const clap_plugin_t *plugin,
                                     double sample_rate,
                                     uint32_t min_frames_count,
                                     uint32_t max_frames_count) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   (void)min_frames_count;
   (void)max_frames_count;
   self->sample_rate = sample_rate;
   self->filter_state_l = 0.0;
   self->filter_state_r = 0.0;
   return true;
}

static void CLAP_ABI plugin_deactivate(const clap_plugin_t *plugin) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   self->filter_state_l = 0.0;
   self->filter_state_r = 0.0;
}

static bool CLAP_ABI plugin_start_processing(const clap_plugin_t *plugin) {
   (void)plugin;
   return true;
}

static void CLAP_ABI plugin_stop_processing(const clap_plugin_t *plugin) {
   (void)plugin;
}

static void CLAP_ABI plugin_reset(const clap_plugin_t *plugin) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   self->filter_state_l = 0.0;
   self->filter_state_r = 0.0;
}

static clap_process_status CLAP_ABI plugin_process(const clap_plugin_t *plugin, const clap_process_t *process) {
   test_plugin_t *self = (test_plugin_t *)plugin->plugin_data;
   if (!process || process->audio_outputs_count < 1 || process->frames_count == 0) {
      return CLAP_PROCESS_CONTINUE;
   }
   const clap_audio_buffer_t *input = process->audio_inputs_count > 0 ? &process->audio_inputs[0] : NULL;
   clap_audio_buffer_t *output = &process->audio_outputs[0];
   double gain = self->params[PARAM_GAIN].value * 2.0;
   double tone = self->params[PARAM_TONE].value;
   double alpha = 0.05 + 0.25 * tone; /* tone-dependent one-pole smoothing */
   uint32_t channels = output->channel_count < 2 ? output->channel_count : 2;
   for (uint32_t channel = 0; channel < channels; channel++) {
      if (!output->data32 || !output->data32[channel]) {
         continue;
      }
      const float *source = (input && input->data32 && channel < input->channel_count) ? input->data32[channel] : NULL;
      double state = channel == 0 ? self->filter_state_l : self->filter_state_r;
      for (uint32_t frame = 0; frame < process->frames_count; frame++) {
         double sample = source ? (double)source[frame] : 0.0;
         state += alpha * (sample * gain - state);
         output->data32[channel][frame] = (float)state;
      }
      if (channel == 0) {
         self->filter_state_l = state;
      } else {
         self->filter_state_r = state;
      }
   }
   return CLAP_PROCESS_CONTINUE;
}

static const void *CLAP_ABI plugin_get_extension(const clap_plugin_t *plugin, const char *id) {
   (void)plugin;
   if (!id) {
      return NULL;
   }
   if (strcmp(id, CLAP_EXT_STATE) == 0) {
      return &plugin_state_ext;
   }
   if (strcmp(id, CLAP_EXT_PARAMS) == 0) {
      return &plugin_params_ext;
   }
   if (strcmp(id, CLAP_EXT_AUDIO_PORTS) == 0) {
      return &plugin_audio_ports_ext;
   }
   return NULL;
}

static void CLAP_ABI plugin_on_main_thread(const clap_plugin_t *plugin) {
   (void)plugin;
}

// ---------------------------------------------------------------------------------------------
// Descriptor, factory and entry
// ---------------------------------------------------------------------------------------------

static const char *const plugin_features[] = {
    CLAP_PLUGIN_FEATURE_AUDIO_EFFECT,
    CLAP_PLUGIN_FEATURE_STEREO,
    NULL,
};

static const clap_plugin_descriptor_t plugin_descriptor = {
    .clap_version = CLAP_VERSION_INIT,
    .id = TEST_PLUGIN_ID,
    .name = "Dawmerge CLAP Test Plugin",
    .vendor = "dawmerge",
    .url = "",
    .manual_url = "",
    .support_url = "",
    .version = "1.0.0",
    .description = "Synthetic stereo effect with three parameters and an opaque state residue",
    .features = plugin_features,
};

static uint32_t CLAP_ABI factory_get_plugin_count(const clap_plugin_factory_t *factory) {
   (void)factory;
   return 1;
}

static const clap_plugin_descriptor_t *CLAP_ABI factory_get_plugin_descriptor(
    const clap_plugin_factory_t *factory, uint32_t index) {
   (void)factory;
   return index == 0 ? &plugin_descriptor : NULL;
}

static const clap_plugin_t *CLAP_ABI factory_create_plugin(const clap_plugin_factory_t *factory,
                                                           const clap_host_t *host,
                                                           const char *plugin_id) {
   (void)factory;
   if (!plugin_id || strcmp(plugin_id, TEST_PLUGIN_ID) != 0) {
      return NULL;
   }
   test_plugin_t *self = (test_plugin_t *)calloc(1, sizeof(test_plugin_t));
   if (!self) {
      return NULL;
   }
   self->host = host;
   self->sample_rate = 48000.0;
   init_params(self);
   self->plugin.desc = &plugin_descriptor;
   self->plugin.plugin_data = self;
   self->plugin.init = plugin_init;
   self->plugin.destroy = plugin_destroy;
   self->plugin.activate = plugin_activate;
   self->plugin.deactivate = plugin_deactivate;
   self->plugin.start_processing = plugin_start_processing;
   self->plugin.stop_processing = plugin_stop_processing;
   self->plugin.reset = plugin_reset;
   self->plugin.process = plugin_process;
   self->plugin.get_extension = plugin_get_extension;
   self->plugin.on_main_thread = plugin_on_main_thread;
   return &self->plugin;
}

static const clap_plugin_factory_t plugin_factory = {
    .get_plugin_count = factory_get_plugin_count,
    .get_plugin_descriptor = factory_get_plugin_descriptor,
    .create_plugin = factory_create_plugin,
};

static bool CLAP_ABI entry_init(const char *plugin_path) {
   (void)plugin_path;
   return true;
}

static void CLAP_ABI entry_deinit(void) {
}

static const void *CLAP_ABI entry_get_factory(const char *factory_id) {
   if (!factory_id) {
      return NULL;
   }
   if (strcmp(factory_id, CLAP_PLUGIN_FACTORY_ID) == 0) {
      return &plugin_factory;
   }
   return NULL;
}

CLAP_EXPORT const clap_plugin_entry_t clap_entry = {
    .clap_version = CLAP_VERSION_INIT,
    .init = entry_init,
    .deinit = entry_deinit,
    .get_factory = entry_get_factory,
};

// ---------------------------------------------------------------------------------------------
// ABI layout export: sizes and field offsets of every mirrored struct, in the order documented
// in README.md and asserted by ClapAbiLayoutTests. Returns the number of entries written.
// ---------------------------------------------------------------------------------------------

CLAP_EXPORT uint32_t dawmerge_abi_layout(uint64_t *out) {
   if (!out) {
      return 0;
   }
   uint32_t i = 0;
#define EMIT_LAYOUT(value) (out[i++] = (uint64_t)(value))
   /* clap_version_t */
   EMIT_LAYOUT(sizeof(clap_version_t));
   EMIT_LAYOUT(offsetof(clap_version_t, major));
   EMIT_LAYOUT(offsetof(clap_version_t, minor));
   EMIT_LAYOUT(offsetof(clap_version_t, revision));
   /* clap_plugin_entry_t */
   EMIT_LAYOUT(sizeof(clap_plugin_entry_t));
   EMIT_LAYOUT(offsetof(clap_plugin_entry_t, clap_version));
   EMIT_LAYOUT(offsetof(clap_plugin_entry_t, init));
   EMIT_LAYOUT(offsetof(clap_plugin_entry_t, deinit));
   EMIT_LAYOUT(offsetof(clap_plugin_entry_t, get_factory));
   /* clap_plugin_descriptor_t */
   EMIT_LAYOUT(sizeof(clap_plugin_descriptor_t));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, clap_version));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, id));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, name));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, vendor));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, url));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, manual_url));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, support_url));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, version));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, description));
   EMIT_LAYOUT(offsetof(clap_plugin_descriptor_t, features));
   /* clap_plugin_t */
   EMIT_LAYOUT(sizeof(clap_plugin_t));
   EMIT_LAYOUT(offsetof(clap_plugin_t, desc));
   EMIT_LAYOUT(offsetof(clap_plugin_t, plugin_data));
   EMIT_LAYOUT(offsetof(clap_plugin_t, init));
   EMIT_LAYOUT(offsetof(clap_plugin_t, destroy));
   EMIT_LAYOUT(offsetof(clap_plugin_t, activate));
   EMIT_LAYOUT(offsetof(clap_plugin_t, deactivate));
   EMIT_LAYOUT(offsetof(clap_plugin_t, start_processing));
   EMIT_LAYOUT(offsetof(clap_plugin_t, stop_processing));
   EMIT_LAYOUT(offsetof(clap_plugin_t, reset));
   EMIT_LAYOUT(offsetof(clap_plugin_t, process));
   EMIT_LAYOUT(offsetof(clap_plugin_t, get_extension));
   EMIT_LAYOUT(offsetof(clap_plugin_t, on_main_thread));
   /* clap_plugin_factory_t */
   EMIT_LAYOUT(sizeof(clap_plugin_factory_t));
   EMIT_LAYOUT(offsetof(clap_plugin_factory_t, get_plugin_count));
   EMIT_LAYOUT(offsetof(clap_plugin_factory_t, get_plugin_descriptor));
   EMIT_LAYOUT(offsetof(clap_plugin_factory_t, create_plugin));
   /* clap_host_t */
   EMIT_LAYOUT(sizeof(clap_host_t));
   EMIT_LAYOUT(offsetof(clap_host_t, clap_version));
   EMIT_LAYOUT(offsetof(clap_host_t, host_data));
   EMIT_LAYOUT(offsetof(clap_host_t, name));
   EMIT_LAYOUT(offsetof(clap_host_t, vendor));
   EMIT_LAYOUT(offsetof(clap_host_t, url));
   EMIT_LAYOUT(offsetof(clap_host_t, version));
   EMIT_LAYOUT(offsetof(clap_host_t, get_extension));
   EMIT_LAYOUT(offsetof(clap_host_t, request_restart));
   EMIT_LAYOUT(offsetof(clap_host_t, request_process));
   EMIT_LAYOUT(offsetof(clap_host_t, request_callback));
   /* clap_plugin_state_t */
   EMIT_LAYOUT(sizeof(clap_plugin_state_t));
   EMIT_LAYOUT(offsetof(clap_plugin_state_t, save));
   EMIT_LAYOUT(offsetof(clap_plugin_state_t, load));
   /* clap_host_state_t */
   EMIT_LAYOUT(sizeof(clap_host_state_t));
   EMIT_LAYOUT(offsetof(clap_host_state_t, mark_dirty));
   /* clap_istream_t */
   EMIT_LAYOUT(sizeof(clap_istream_t));
   EMIT_LAYOUT(offsetof(clap_istream_t, ctx));
   EMIT_LAYOUT(offsetof(clap_istream_t, read));
   /* clap_ostream_t */
   EMIT_LAYOUT(sizeof(clap_ostream_t));
   EMIT_LAYOUT(offsetof(clap_ostream_t, ctx));
   EMIT_LAYOUT(offsetof(clap_ostream_t, write));
   /* clap_plugin_params_t */
   EMIT_LAYOUT(sizeof(clap_plugin_params_t));
   EMIT_LAYOUT(offsetof(clap_plugin_params_t, count));
   EMIT_LAYOUT(offsetof(clap_plugin_params_t, get_info));
   EMIT_LAYOUT(offsetof(clap_plugin_params_t, get_value));
   EMIT_LAYOUT(offsetof(clap_plugin_params_t, value_to_text));
   EMIT_LAYOUT(offsetof(clap_plugin_params_t, text_to_value));
   EMIT_LAYOUT(offsetof(clap_plugin_params_t, flush));
   /* clap_host_params_t */
   EMIT_LAYOUT(sizeof(clap_host_params_t));
   EMIT_LAYOUT(offsetof(clap_host_params_t, rescan));
   EMIT_LAYOUT(offsetof(clap_host_params_t, clear));
   EMIT_LAYOUT(offsetof(clap_host_params_t, request_flush));
   /* clap_param_info_t */
   EMIT_LAYOUT(sizeof(clap_param_info_t));
   EMIT_LAYOUT(offsetof(clap_param_info_t, id));
   EMIT_LAYOUT(offsetof(clap_param_info_t, flags));
   EMIT_LAYOUT(offsetof(clap_param_info_t, cookie));
   EMIT_LAYOUT(offsetof(clap_param_info_t, name));
   EMIT_LAYOUT(offsetof(clap_param_info_t, module));
   EMIT_LAYOUT(offsetof(clap_param_info_t, min_value));
   EMIT_LAYOUT(offsetof(clap_param_info_t, max_value));
   EMIT_LAYOUT(offsetof(clap_param_info_t, default_value));
   /* clap_input_events_t */
   EMIT_LAYOUT(sizeof(clap_input_events_t));
   EMIT_LAYOUT(offsetof(clap_input_events_t, ctx));
   EMIT_LAYOUT(offsetof(clap_input_events_t, size));
   EMIT_LAYOUT(offsetof(clap_input_events_t, get));
   /* clap_output_events_t */
   EMIT_LAYOUT(sizeof(clap_output_events_t));
   EMIT_LAYOUT(offsetof(clap_output_events_t, ctx));
   EMIT_LAYOUT(offsetof(clap_output_events_t, try_push));
   /* clap_event_header_t */
   EMIT_LAYOUT(sizeof(clap_event_header_t));
   EMIT_LAYOUT(offsetof(clap_event_header_t, size));
   EMIT_LAYOUT(offsetof(clap_event_header_t, time));
   EMIT_LAYOUT(offsetof(clap_event_header_t, space_id));
   EMIT_LAYOUT(offsetof(clap_event_header_t, type));
   EMIT_LAYOUT(offsetof(clap_event_header_t, flags));
   /* clap_event_param_value_t */
   EMIT_LAYOUT(sizeof(clap_event_param_value_t));
   EMIT_LAYOUT(offsetof(clap_event_param_value_t, header));
   EMIT_LAYOUT(offsetof(clap_event_param_value_t, param_id));
   EMIT_LAYOUT(offsetof(clap_event_param_value_t, cookie));
   EMIT_LAYOUT(offsetof(clap_event_param_value_t, note_id));
   EMIT_LAYOUT(offsetof(clap_event_param_value_t, port_index));
   EMIT_LAYOUT(offsetof(clap_event_param_value_t, channel));
   EMIT_LAYOUT(offsetof(clap_event_param_value_t, key));
   EMIT_LAYOUT(offsetof(clap_event_param_value_t, value));
#undef EMIT_LAYOUT
   return i;
}
