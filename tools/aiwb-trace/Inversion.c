// The native routine answers both "is this player moving inside?" and
// "where should this player go?". Pass the calling site to the role hook.
// Do not infer the kind of request from call order or from a previous tick.
#include <stdint.h>
typedef uint32_t (*RoleRoute)(void *, void *, void *, void *, void *, void *);
static RoleRoute route;

void aiwb_set_route(RoleRoute callback) { route = callback; }

uint32_t aiwb_invert(void *player, void *state, void *source, void *point, void *context) {
    return route(player, state, source, point, context, __builtin_return_address(0));
}

// FM's training selector and profile use the same attribute query.
typedef int (*AttributeRoute)(int32_t, uint64_t, uint8_t *, void *);
static AttributeRoute attributes;

void aiwb_set_attributes(AttributeRoute callback) { attributes = callback; }

typedef int32_t (*ConceptRoute)(const uint64_t *, void *);
static ConceptRoute concept_route;
void aiwb_set_concept(ConceptRoute callback) { concept_route = callback; }

int32_t aiwb_concept(const uint64_t *role) {
    return concept_route(role, __builtin_return_address(0));
}

int aiwb_attribute(int32_t id, uint64_t mask, uint8_t *critical) {
    return attributes(id, mask, critical, __builtin_return_address(0));
}

// Only these two calls inside the profile builder share an iteration bit.
// Preserve the caller so the common position cache and all other consumers
// can continue using the stock masks.
typedef uint64_t (*MenuRoute)(uint64_t, void *);
typedef uintptr_t (*ProfileRoute)(void *, void *, void *, uint32_t, uint64_t,
                                  void *, void *, uint32_t, void *);
static MenuRoute menu;
static ProfileRoute profile;

void aiwb_set_menus(MenuRoute choices, ProfileRoute row) {
    menu = choices;
    profile = row;
}

uint64_t aiwb_menu(uint64_t index) {
    return menu(index, __builtin_return_address(0));
}

uintptr_t aiwb_profile(void *row, void *context, void *player, uint32_t slot,
                       uint64_t role, void *staff, void *other, uint32_t mode) {
    return profile(row, context, player, slot, role, staff, other, mode, __builtin_return_address(0));
}
