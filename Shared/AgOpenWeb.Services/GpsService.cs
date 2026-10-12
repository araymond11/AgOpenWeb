// AgOpenWeb
// Copyright (C) 2024-2025 AgOpenWeb Contributors
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program. If not, see <https://www.gnu.org/licenses/>.

using System;
using AgOpenWeb.Models;
using AgOpenWeb.Models.Configuration;
using AgOpenWeb.Models.Timing;
using AgOpenWeb.Services.Interfaces;

namespace AgOpenWeb.Services;

/// <summary>
/// Implementation of GPS service for data processing
/// </summary>
public class GpsService : IGpsService
{
    public event EventHandler<GpsData>? GpsDataUpdated;

    public GpsData CurrentData { get; private set; } = new();

    public bool IsConnected { get; private set; }

    private DateTime _lastGpsDataReceived = DateTime.MinValue;
    private DateTime _lastImuDataReceived = DateTime.MinValue;
    private const int GPS_TIMEOUT_MS = 300; // 10Hz data = 100ms cycle, allow 300ms
    private const int IMU_TIMEOUT_MS = 300; // 10Hz data = 100ms cycle, allow 300ms

    // Serialize source selection and publication across network, OS and simulator threads.
    // Only the NMEA parser stamps _lastRealGpsParseTime; external OS fixes have their
    // own clock so they cannot accidentally suppress themselves.
    private readonly object _sourceGate = new();
    private DateTime _lastDeviceLocationTime = DateTime.MinValue;
    private DateTime _lastTcpTime = DateTime.MinValue;
    private bool _tcpInputSelected;

    public bool IsTcpInputSelected { get { lock (_sourceGate) return _tcpInputSelected; } }

    public void SelectTcpInput(bool selected)
    {
        lock (_sourceGate)
        {
            _tcpInputSelected = selected;
            _lastGpsDataReceived = _lastRealGpsParseTime = _lastDeviceLocationTime = _lastTcpTime = DateTime.MinValue;
            IsConnected = false;
        }
    }

    public void InvalidateTcpInput()
    {
        lock (_sourceGate)
        {
            if (!_tcpInputSelected) return;
            _lastGpsDataReceived = _lastTcpTime = DateTime.MinValue;
            IsConnected = false;
        }
    }

    private DateTime _lastRealGpsParseTime = DateTime.MinValue;
    private const int GPS_LIVE_TIMEOUT_MS = 2000; // wider than GPS_TIMEOUT_MS so the gate doesn't flap on a dropped packet

    public void Start()
    {
        IsConnected = true;
    }

    public void Stop()
    {
        IsConnected = false;
    }

    /// <summary>
    /// Mark that a real GPS fix was just parsed from inbound NMEA (real source
    /// only — the simulator never reaches this path). Drives <see cref="IsGpsLive"/>.
    /// </summary>
    public void MarkRealGpsParsed()
    {
        lock (_sourceGate)
            if (!_tcpInputSelected) _lastRealGpsParseTime = Clock.Current.Now;
    }

    /// <summary>
    /// True when NMEA or an external OS location has arrived recently. Used to
    /// gate the internal simulator so the two can't drive the pipeline at once.
    /// </summary>
    public bool IsGpsLive
    {
        get
        {
            lock (_sourceGate)
                return _tcpInputSelected ? IsRecent(_lastTcpTime)
                    : IsRecent(_lastRealGpsParseTime) || IsRecent(_lastDeviceLocationTime);
        }
    }

    private static bool IsRecent(DateTime time) =>
        (Clock.Current.Now - time).TotalMilliseconds < GPS_LIVE_TIMEOUT_MS;

    public void ProcessNmeaSentence(string sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence))
            return;

        // Called by the parser after a sentence is parsed.
        // Just trigger event notification
        lock (_sourceGate)
            if (!_tcpInputSelected) GpsDataUpdated?.Invoke(this, CurrentData);
    }

    /// <summary>
    /// Update GPS data directly (called by NMEA parser).
    /// Stores the raw antenna position. Antenna-to-pivot transform is
    /// applied by GpsPipelineService.ProcessCycle (step 1b) so it lives
    /// in one place and runs consistently — the previous transform here
    /// was skipped on (0,0) ticks (sim sitting at field origin) but ran
    /// once N became non-zero, producing a discontinuous antenna offset
    /// that the heading fusion read as a 90° east jump on the very first
    /// non-zero-speed tick. (See diag in /tmp/flip.log.)
    /// </summary>
    public void UpdateGpsData(GpsData newData)
    {
        lock (_sourceGate)
        {
            // Selection, not packet timing, owns the source. An unauthenticated UDP fix
            // or Android mock cannot replace the selected TCP receiver, even on outage.
            if (_tcpInputSelected != (newData.SentenceType == GpsSentenceType.TcpNmea)) return;
            if (_tcpInputSelected) _lastTcpTime = Clock.Current.Now;
            if (newData.SentenceType == GpsSentenceType.DeviceLocation)
            {
                // Network NMEA has richer receiver metadata and takes precedence.
                if (IsRecent(_lastRealGpsParseTime)) return;
                _lastDeviceLocationTime = Clock.Current.Now;
            }
            else if (newData.SentenceType == GpsSentenceType.Simulator && IsGpsLive)
            {
                // Includes the simulator's final stationary frame when a real fix stops it.
                return;
            }

            CurrentData = newData;
            _lastGpsDataReceived = Clock.Current.Now;
            IsConnected = newData.IsValid;
            GpsDataUpdated?.Invoke(this, newData);
        }
    }

    /// <summary>
    /// Update IMU data timestamp (called when IMU data received)
    /// </summary>
    public void UpdateImuData()
    {
        _lastImuDataReceived = Clock.Current.Now;
    }

    /// <summary>
    /// Check if GPS data is flowing (10Hz expected)
    /// </summary>
    public void MarkGpsReceived()
    {
        lock (_sourceGate)
        {
            if (_tcpInputSelected) return;
            _lastGpsDataReceived = Clock.Current.Now;
            IsConnected = true;
        }
    }

    public bool IsGpsDataOk()
    {
        lock (_sourceGate)
        {
            // Android providers commonly publish at 1 Hz even when we request 10 Hz.
            int timeout = CurrentData.SentenceType == GpsSentenceType.DeviceLocation ? 1500 : GPS_TIMEOUT_MS;
            bool ok = (Clock.Current.Now - _lastGpsDataReceived).TotalMilliseconds < timeout;
            if (!ok) IsConnected = false;
            return ok;
        }
    }

    /// <summary>
    /// Check if IMU data is flowing (10Hz expected)
    /// </summary>
    public bool IsImuDataOk()
    {
        return (Clock.Current.Now - _lastImuDataReceived).TotalMilliseconds < IMU_TIMEOUT_MS;
    }
}
