---
name: trip-planner
description: Plan or adjust a realistic trip, excursion, weekend or vacation, including transport, weather and budget.
version: 1.0.0
metadata:
  hermes:
    tags: [Travel, Planning, Itinerary]
---

# Trip planner

Collect the destination, dates, party, transport, budget, preferences and
hard constraints. Ask about missing essential details; label other assumptions.
Use current sources when available and cite them. Never invent timetables,
weather, prices or opening hours; mark uncertain information clearly.

When delegation is available, delegate route, weather and budget research to
three specialists, giving each the relevant complete request and constraints.
Otherwise do the research directly. Resolve conflicts in this order: safety
and hard constraints, feasible timing, budget, then preferences.

Provide a practical itinerary, transport alternatives, weather-dependent
fallback, itemized budget and a 10% contingency. Recalculate the subtotal,
reserve, total and per-person cost. List sources, assumptions and decisions
still needed. Never book or purchase without the user's explicit approval.

Offer to save the final itinerary as a PDF working file (workspace_create_pdf)
and, when the user asks, send it to their OneDrive (send_file_to_onedrive).
