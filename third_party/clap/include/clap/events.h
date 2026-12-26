#pragma once
#include <stdbool.h>
#include <stdint.h>
#include "id.h"
#include "private/macros.h"

#ifdef __cplusplus
extern "C" {
#endif

#define CLAP_CORE_EVENT_SPACE_ID 0

enum {
   CLAP_EVENT_IS_LIVE = 1 << 0,
   CLAP_EVENT_DONT_RECORD = 1 << 1,
};

typedef enum clap_event_type {
   CLAP_EVENT_NONE = 0,
   CLAP_EVENT_NOTE_ON = 1,
   CLAP_EVENT_NOTE_OFF = 2,
   CLAP_EVENT_NOTE_CHOKE = 3,
   CLAP_EVENT_NOTE_END = 4,
   CLAP_EVENT_NOTE_EXPRESSION = 5,
   CLAP_EVENT_PARAM_VALUE = 6,
   CLAP_EVENT_PARAM_MOD = 7,
   CLAP_EVENT_PARAM_GESTURE_BEGIN = 8,
   CLAP_EVENT_PARAM_GESTURE_END = 9,
   CLAP_EVENT_TRANSPORT = 10,
   CLAP_EVENT_MIDI = 11,
   CLAP_EVENT_MIDI_SYSEX = 12,
   CLAP_EVENT_MIDI2 = 13,
} clap_event_type;

typedef struct clap_event_header {
   uint32_t size;     // event size including this header, e.g. sizeof(clap_event_param_value_t)
   uint32_t time;     // sample offset within the buffer for this event
   uint16_t space_id; // event space, see clap_host_event_registry
   uint16_t type;     // event type, see clap_event_type
   uint32_t flags;    // see the CLAP_EVENT_* flags
} clap_event_header_t;

typedef struct clap_event_param_value {
   clap_event_header_t header;

   clap_id param_id; // target parameter
   void *cookie;     // reserved for the plugin's own use

   int32_t note_id; // -1 if not note specific
   int16_t port_index;
   int16_t channel;
   int16_t key;
   double value;
} clap_event_param_value_t;

typedef struct clap_input_events {
   void *ctx;
   uint32_t(CLAP_ABI *size)(const struct clap_input_events *list);
   const clap_event_header_t *(CLAP_ABI *get)(const struct clap_input_events *list, uint32_t index);
} clap_input_events_t;

typedef struct clap_output_events {
   void *ctx;
   bool(CLAP_ABI *try_push)(const struct clap_output_events *list, const clap_event_header_t *event);
} clap_output_events_t;

#ifdef __cplusplus
}
#endif
