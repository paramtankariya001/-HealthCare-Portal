document.addEventListener('DOMContentLoaded', () => { document.querySelectorAll('.slot:not(.disabled)').forEach(slot => slot.addEventListener('click', () => { document.querySelectorAll('.slot').forEach(item => item.classList.remove('active')); slot.classList.add('active'); })); });

// Only the initial date is flexible. Explicit date selections always use that exact day.
async function loadBookingAvailability(endpoint, doctorId, date, suggestDate, signal) {
    const candidate = new Date(date + 'T00:00:00Z');
    for (let offset = 0; offset <= (suggestDate ? 7 : 0); offset++) {
        const day = candidate.toISOString().slice(0, 10);
        const query = new URLSearchParams({ doctorId, date: day });
        const response = await fetch(endpoint + '?' + query, { signal });
        if (!response.ok) throw new Error('Availability request failed');
        const slots = await response.json();
        if (slots.length) return { day, slots };
        candidate.setUTCDate(candidate.getUTCDate() + 1);
    }
    return { day: date, slots: [] };
}