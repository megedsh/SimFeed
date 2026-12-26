/**
 * The live connection to one world: send telemetry and camera movement, receive feedback and events.
 * It connects again by itself when it is lost.
 */
export class WorldConnection {
    address;
    socket;
    timer;
    wait = 250;
    closed = false;
    listeners = {};
    constructor(address) {
        this.address = address;
        this.open();
    }
    get connected() { return this.socket?.readyState === WebSocket.OPEN; }
    /** Calls the listener from now on. Returns a function that stops it. */
    on(name, listener) {
        const set = this.listeners[name] ?? new Set();
        this.listeners[name] = set;
        set.add(listener);
        return () => { set.delete(listener); };
    }
    /** Sends movement. False when there is no connection: old positions are not worth keeping. */
    sendTelemetry(telemetry) { return this.send({ type: 'telemetry', ...telemetry }); }
    /** Turns or zooms a camera at a steady speed. Repeat it at least every second for as long as it should go on. */
    sendPtz(ptz) { return this.send({ type: 'ptz', ...ptz }); }
    moveEntity(id, coordinates, orientation, velocityEnu) { return this.sendTelemetry({ entities: [{ id, coordinates, orientation, velocityEnu }] }); }
    moveMount(id, coordinates, orientation) { return this.sendTelemetry({ mounts: [{ id, coordinates, orientation }] }); }
    pointCamera(mountId, camera) { return this.sendTelemetry({ cameras: [{ mountId, ...camera }] }); }
    close() {
        this.closed = true;
        clearTimeout(this.timer);
        this.socket?.close();
    }
    send(message) {
        if (this.socket?.readyState !== WebSocket.OPEN)
            return false;
        this.socket.send(JSON.stringify(message));
        return true;
    }
    open() {
        const socket = this.socket = new WebSocket(this.address);
        let opened = false;
        socket.onopen = () => {
            opened = true;
            this.wait = 250;
            this.emit('connected', true);
        };
        socket.onmessage = e => {
            const message = JSON.parse(e.data);
            if (message.type === 'event' && message.change === 'worldRemoved')
                this.closed = true; // there is nothing to connect to again
            if (message.type === 'feedback')
                this.emit('feedback', message);
            else if (message.type === 'entity-feedback')
                this.emit('entityFeedback', message);
            else if (message.type === 'event')
                this.emit('event', message);
            else if (message.type === 'error')
                this.emit('error', message);
        };
        socket.onclose = () => {
            if (opened)
                this.emit('connected', false);
            if (this.closed)
                return;
            this.timer = setTimeout(() => this.open(), this.wait);
            this.wait = Math.min(this.wait * 2, 5000);
        };
    }
    emit(name, value) {
        this.listeners[name]?.forEach(listener => listener(value));
    }
}
