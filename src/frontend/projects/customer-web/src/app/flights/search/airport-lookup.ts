import { HttpClient } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { Api, searchAirports, type AirportResponse } from '@travel-booking/api-client';
import { type Observable, map, tap } from 'rxjs';

/**
 * Our airport lookup (GET /api/v1/flights/airports): public reference data, never a supplier call. It remembers every
 * airport it has returned by code, so a code set from elsewhere (a link, the swap control, a popular route) can show
 * its airport's name without asking again. Browser-only: callers never fetch during the server render.
 */
@Injectable({ providedIn: 'root' })
export class AirportLookup {
  private readonly http = inject(HttpClient);
  private readonly api = inject(Api);
  private readonly airports = new Map<string, AirportResponse>();

  search(query: string, limit = 8): Observable<readonly AirportResponse[]> {
    return searchAirports(this.http, this.api.rootUrl, { query, limit }).pipe(
      map((response) => response.body.airports),
      tap((airports) => airports.forEach((airport) => this.airports.set(airport.code, airport))),
    );
  }

  /** An airport this page has already been told about, by its code. */
  known(code: string): AirportResponse | undefined {
    return this.airports.get(code.toUpperCase());
  }
}
